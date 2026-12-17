using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AleappReader.Core.Modules;
using Itinero;
using Itinero.IO.Osm;
using Itinero.Osm.Vehicles;
using OsmSharp;
using OsmSharp.Streams;
using Box = (double S, double W, double N, double E);

namespace AleappReader.Core;

/// <summary>The road data of the journeys of one report, built in the background so that a journey's estimated route is
/// computed at once (spec 2026-11-09-estimated-route-design.md, revision 3, part A): for each road file, one Itinero file
/// with the roads of the boxes of all the journeys it covers. A journey it does not cover is read on request, as before.</summary>
public sealed partial class JourneyRoads
{
    /// <summary>The layout of the built file; a change gives new keys, so the files are built again.</summary>
    public const int Format = 1;

    static readonly ConditionalWeakTable<CaseSession, JourneyRoads> Table = new();
    // ponytail: one build at a time in the whole application, a second report waits (spec, decision Resources)
    static readonly BlockingCollection<Job> Jobs = new();
    static readonly Lazy<Thread> Worker = new(() =>
    {
        var t = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.Lowest, Name = "LEXIS journey roads" };
        t.Start();
        return t;
    });

    sealed record Job(JourneyRoads Owner, string Pbf, IReadOnlyList<Box> Boxes, string Key);

    readonly CaseSession _s;
    readonly string _dir;
    readonly CancellationTokenSource _cts = new();
    readonly object _gate = new();
    readonly Dictionary<string, (string Key, IReadOnlyList<Box> Boxes)> _ready = new(StringComparer.OrdinalIgnoreCase); // road file -> built file
    readonly Dictionary<string, (RouterDb Db, FileStream File)> _open = [];                                               // key -> opened file
    Task _journeys = Task.CompletedTask;
    int _pending;
    string? _failed;

    JourneyRoads(CaseSession s) => (_s, _dir) = (s, ModuleStore.For(s, "routes").MediaDir);

    /// <summary>Raised on a worker thread (or the thread calling <see cref="Built"/>) when a report's road data change state. A handler must not wait for the UI thread
    /// (BeginInvoke or InvokeAsync, never Invoke): <see cref="Forget"/> waits on it for the journeys' search.</summary>
    public static event Action? Changed;

    /// <summary>The road data of an open report, one per report. Called only when the report opens
    /// (MainViewModel.OpenCaseAsync): called after <see cref="Forget"/>, it would add the closed report again.</summary>
    public static JourneyRoads For(CaseSession s) => Table.GetValue(s, x => new JourneyRoads(x));

    /// <summary>The road data of a report that <see cref="For"/> added and <see cref="Forget"/> has not removed; null
    /// otherwise, and never adds one. What the App reads (Status, Built) goes through here.</summary>
    public static JourneyRoads? Find(CaseSession s) => Table.TryGetValue(s, out var r) ? r : null;

    /// <summary>The report is closing: its build is cancelled (the token is checked at each OSM object), a running search of
    /// its journeys is waited for, its opened files are closed. A job of the report still queued does nothing.</summary>
    public static void Forget(CaseSession s)
    {
        if (!Table.TryGetValue(s, out var r)) return;
        Table.Remove(s);
        r._cts.Cancel();
        Task journeys;
        lock (r._gate) journeys = r._journeys;
        journeys.Wait();
        lock (r._gate)
        {
            foreach (var (db, file) in r._open.Values)
                lock (db) file.Dispose();
            r._open.Clear();
        }
    }

    /// <summary>Finds the report's journeys and queues the road data they need, off the calling thread: a group whose file
    /// already exists is ready at once. The maps are copied; the settings stay in the App.</summary>
    public void Prepare(IReadOnlyList<OfflineMap> maps, string? chosen)
    {
        var copy = maps.ToList();
        lock (_gate) _journeys = _journeys.ContinueWith(_ => Search(copy, chosen), TaskScheduler.Default);
    }

    /// <summary><see cref="Prepare"/> for every open report: the offline maps or the OSM file changed.</summary>
    public static void PrepareAll(IReadOnlyList<OfflineMap> maps, string? chosen)
    {
        foreach (var (_, r) in Table) r.Prepare(maps, chosen);
    }

    /// <summary>The line under the map's information bar; null when no road file covers a journey of the report.</summary>
    public string? Status
    {
        get
        {
            lock (_gate)
                return _failed is { } f ? Loc.T("Road data for the journeys: not prepared: {0}", f)
                    : _pending > 0 ? Loc.T("Road data for the journeys: preparing…")
                    : _ready.Count > 0 ? Loc.T("Road data for the journeys: ready")
                    : null;
        }
    }

    /// <summary>The built road data for a journey on <paramref name="pbf"/>: when the road file still gives the key of a ready
    /// file and one of its boxes holds the journey's <see cref="EstimatedRoutes.Area"/>, that file, opened once and kept until
    /// <see cref="Forget"/>. Null otherwise (not built yet, failed, the road file changed, the journey outside), and the journey
    /// is read on request.</summary>
    public RouterDb? Built(string pbf, IReadOnlyList<(double Lat, double Lon)> pts)
    {
        if (pts.Count < 2) return null;
        var area = EstimatedRoutes.Area(pts);
        string? path = null;
        FileStream? f = null;
        lock (_gate)
            try
            {
                if (!_ready.TryGetValue(pbf, out var r) || !File.Exists(pbf) || Key(pbf, r.Boxes) != r.Key
                    || !r.Boxes.Any(b => area.S >= b.S && area.N <= b.N && area.W >= b.W && area.E <= b.E)) return null;
                if (_open.TryGetValue(r.Key, out var o)) return o.Db;
                f = new FileStream(path = Path.Combine(_dir, r.Key + ".routerdb"), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                var db = RouterDb.Deserialize(f, RouterDbProfile.NoCache);
                _open[r.Key] = (db, f);
                return db;
            }
            catch (Exception) when (path is null) { return null; } // the road file changed or was removed meanwhile
            catch (Exception e) // the built file cannot be read: the reason in the status, the file deleted so the next prepare builds it again
            {
                f?.Dispose();
                _ready.Remove(pbf);
                _failed = e.GetType().Name + ": " + e.Message;
                try { File.Delete(path!); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }   // path set: the filter above took null
            }
        Raise(); // the journey is read on request
        return null;
    }

    void Search(IReadOnlyList<OfflineMap> maps, string? chosen)
    {
        try
        {
            var groups = Plan(Journeys(_s, _cts.Token), maps, chosen);
            lock (_gate)
            {
                _failed = null;
                _ready.Clear(); // only the road files of this plan: a map removed or another file chosen is no longer ready
                foreach (var (pbf, boxes) in groups)
                {
                    var key = Key(pbf, boxes);
                    if (File.Exists(Path.Combine(_dir, key + ".routerdb"))) _ready[pbf] = (key, boxes);
                    else
                    {
                        _pending++;
                        _ = Worker.Value;
                        Jobs.Add(new Job(this, pbf, boxes, key));
                    }
                }
            }
        }
        catch (OperationCanceledException) { return; } // the report was closed
        catch (Exception e) { lock (_gate) _failed = e.GetType().Name + ": " + e.Message; }
        Raise();
    }

    /// <summary>The names a build gives: the key, then .routerdb, or .routerdb.part while it is written. Only these are deleted.</summary>
    [GeneratedRegex(@"^[0-9a-f]{16}\.routerdb(\.part)?$")]
    private static partial Regex BuiltName();

    // ponytail: a handler that throws is ignored (written to the debug output only), so it can neither fault the search
    // Forget waits on (the report's closing) nor stop the worker; the App's handler only queues a refresh on the dispatcher
    static void Raise()
    {
        try { Changed?.Invoke(); } catch (Exception e) { Debug.WriteLine(e); }
    }

    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool SetThreadPriority(IntPtr thread, int priority);

    static void Work()
    {
        if (OperatingSystem.IsWindows()) SetThreadPriority(GetCurrentThread(), 0x00010000); // THREAD_MODE_BACKGROUND_BEGIN: low I/O and memory priority too
        foreach (var job in Jobs.GetConsumingEnumerable()) job.Owner.Do(job);
    }

    /// <summary>One build, in a catch of every exception: no file, the type and message in the status and in build.log, the
    /// journeys stay on the read on request (spec, decision Failure). build.log never holds a position.</summary>
    void Do(Job job)
    {
        if (_cts.IsCancellationRequested) return; // the report was closed
        var target = Path.Combine(_dir, job.Key + ".routerdb");
        var watch = Stopwatch.StartNew();
        string? failed = null;
        try
        {
            if (!File.Exists(target))
            {
                Directory.CreateDirectory(_dir);
                HashSet<string> keep;
                lock (_gate) keep = [job.Key, .. _ready.Where(x => !string.Equals(x.Key, job.Pbf, StringComparison.OrdinalIgnoreCase)).Select(x => x.Value.Key)];
                foreach (var old in Directory.GetFiles(_dir).Where(x => BuiltName().IsMatch(Path.GetFileName(x)) && (x.EndsWith(".part", StringComparison.Ordinal) || !keep.Contains(Path.GetFileName(x)[..16]))))
                    try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Build(job.Pbf, job.Boxes, target, _cts.Token);
            }
        }
        catch (Exception e) { failed = e is OperationCanceledException ? "cancelled" : e.GetType().Name + ": " + e.Message; }
        try
        {
            File.AppendAllText(Path.Combine(_dir, "build.log"), FormattableString.Invariant(
                $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC\t{Path.GetFileName(job.Pbf)}\t{job.Boxes.Count} boxes\t{watch.Elapsed.TotalSeconds:0.0} s\t{failed ?? "ready"}") + Environment.NewLine);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the status tells the result anyway
        lock (_gate)
        {
            _pending--;
            if (failed is null) _ready[job.Pbf] = (job.Key, job.Boxes);
            else if (!_cts.IsCancellationRequested) _failed = failed;
        }
        Raise();
    }

    /// <summary>The positions of each record holding a route (<see cref="GeoExtractor.RouteOrder"/>), in step order: the
    /// positions MapViewModel.Journey gives. One read-only connection, closed before it returns; the token is checked
    /// between artifacts.</summary>
    public static IReadOnlyList<IReadOnlyList<(double Lat, double Lon)>> Journeys(CaseSession s, CancellationToken ct)
    {
        var found = new List<IReadOnlyList<(double Lat, double Lon)>>();
        using var con = s.OpenDb();
        foreach (var a in s.Manifest.Artifacts.Where(a => GeoExtractor.RouteOrder(GeoExtractor.GeoPairs(a)) is not null))
        {
            ct.ThrowIfCancellationRequested();
            found.AddRange(GeoExtractor.Extract(con, a).Where(p => p.Step is not null).GroupBy(p => p.RowId)
                .Select(g => (IReadOnlyList<(double Lat, double Lon)>)g.OrderBy(p => p.Step).Select(p => (p.Lat, p.Lon)).ToList()));
        }
        return found;
    }

    /// <summary>The road files to build and their boxes: a journey goes to the road data of the smallest offline map that
    /// holds it, else to <paramref name="chosen"/> when that file exists; a journey neither covers is left out. Each box is
    /// the journey's <see cref="EstimatedRoutes.Area"/>, the boxes sorted and distinct.</summary>
    public static IReadOnlyList<(string Pbf, IReadOnlyList<Box> Boxes)> Plan(IReadOnlyList<IReadOnlyList<(double Lat, double Lon)>> journeys,
        IReadOnlyList<OfflineMap> maps, string? chosen)
    {
        var file = chosen is not null && File.Exists(chosen) ? chosen : null;
        return [.. journeys.Where(j => j.Count >= 2).Select(j => (Pbf: OfflineMaps.RoadsFor(maps, j) ?? file, Box: EstimatedRoutes.Area(j)))
            .Where(x => x.Pbf is not null).GroupBy(x => x.Pbf!, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, (IReadOnlyList<Box>)g.Select(x => x.Box).Distinct().Order().ToList()))];
    }

    /// <summary>The name of the built file: the first 16 hex characters of a SHA-256 of the road file's name, size and
    /// modification time (UTC), <see cref="Format"/>, the engine, the profiles and the sorted boxes, in the invariant culture.</summary>
    public static string Key(string pbf, IReadOnlyList<Box> boxes)
    {
        var f = new FileInfo(pbf);
        string[] parts = [f.Name, f.Length.ToString(CultureInfo.InvariantCulture), f.LastWriteTimeUtc.ToString("O", CultureInfo.InvariantCulture),
            Format.ToString(CultureInfo.InvariantCulture), EstimatedRoutes.Engine, "car,foot,bicycle",
            .. boxes.Order().Select(b => FormattableString.Invariant($"{b.S},{b.W},{b.N},{b.E}"))];
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", parts))))[..16];
    }

    /// <summary>Pass 1: the nodes inside a box; the ways with one of them, with all their nodes; the relations the engine
    /// reads on those ways (turn restrictions, bicycle routes). The road file is read as Geofabrik writes it: nodes, then
    /// ways, then relations.</summary>
    public static (HashSet<long> Nodes, HashSet<long> Ways, HashSet<long> Relations) Kept(string pbf, IReadOnlyList<Box> boxes, CancellationToken ct)
    {
        HashSet<long> inside = [], nodes = [], ways = [], relations = [];
        foreach (var g in Read(pbf, ct))
        {
            if (g is Node { Id: { } n, Latitude: { } lat, Longitude: { } lon })
            {
                if (boxes.Any(b => lat >= b.S && lat <= b.N && lon >= b.W && lon <= b.E)) inside.Add(n);
            }
            else if (g is Way { Id: { } w, Nodes: { } ns } && ns.Any(inside.Contains))
            {
                ways.Add(w);
                nodes.UnionWith(ns);
            }
            else if (g is Relation { Id: { } r, Members: { } ms, Tags: { } t }
                     && (t.Contains("type", "restriction") || (t.Contains("type", "route") && t.Contains("route", "bicycle")))
                     && ms.Any(m => m.Type == OsmGeoType.Way && ways.Contains(m.Id)))
                relations.Add(r);
        }
        return (nodes, ways, relations);
    }

    /// <summary>Builds <paramref name="target"/>: pass 1 (<see cref="Kept"/>), then pass 2 gives what it kept to the
    /// engine's loader, which reads its source twice (each enumeration opens the file again). Written to a .part, then
    /// renamed; a .part not renamed is deleted.</summary>
    public static void Build(string pbf, IReadOnlyList<Box> boxes, string target, CancellationToken ct)
    {
        var part = target + ".part";
        try
        {
            var (nodes, ways, relations) = Kept(pbf, boxes, ct);
            var db = new RouterDb();
            db.LoadOsmData(new OsmEnumerableStreamSource(Read(pbf, ct).Where(g => g.Id is { } id && g.Type switch
            {
                OsmGeoType.Node => nodes.Contains(id),
                OsmGeoType.Way => ways.Contains(id),
                _ => relations.Contains(id),
            })), Vehicle.Car, Vehicle.Pedestrian, Vehicle.Bicycle);
            using (var f = File.Create(part)) db.Serialize(f);
            File.Move(part, target, true);
        }
        finally
        {
            if (File.Exists(part)) File.Delete(part);
        }
    }

    /// <summary>The objects of the road file, the token checked at each one; the file shared for reading and deletion, so
    /// the Offline maps dialog can still delete it.</summary>
    static IEnumerable<OsmGeo> Read(string pbf, CancellationToken ct)
    {
        using var f = new FileStream(pbf, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        foreach (var g in new PBFOsmStreamSource(f))
        {
            ct.ThrowIfCancellationRequested();
            yield return g;
        }
    }
}
