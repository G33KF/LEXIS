using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>The record a position belongs to: ("row", "table#rowid") for an artifact row, ("media", path) for a file.</summary>
public sealed record GeoRef(string Kind, string Id)
{
    public static GeoRef Row(ArtifactInfo a, long rowId) => new("row", FormattableString.Invariant($"{a.TableName}#{rowId}"));
    public static GeoRef Media(string path) => new("media", path);
}

/// <summary>A position to find the address of, with its record and, in Device, the address that record itself carries.</summary>
public sealed record AddressPoint(double Lat, double Lon, GeoRef? Ref, string? Device = null);

/// <summary>One saved address of a rounded position, from the offline data or from Nominatim, as the JSON of its
/// <see cref="OfflineAddress"/> or <see cref="OnlineAddress"/> with the data version it came from.</summary>
public sealed record AddressRecord(string Key, string Source, string Json, CapQuality? Cap, string DataVersion, double? DistanceM, DateTimeOffset At)
{
    /// <summary>NoOnline: Nominatim was asked and had no address there, so the key is not sent again.</summary>
    public const string Offline = "offline", Online = "online", NoOnline = "online-none";

    public static AddressRecord Of(OfflineAddress a, string key, DateTimeOffset at) =>
        new(key, Offline, JsonSerializer.Serialize(a), a.Cap.Quality, $"{a.Release}; GeoNames {CapIt.Date}", a.DistanceM, at);

    public static AddressRecord Of(OnlineAddress a) => new(a.Key, Online, JsonSerializer.Serialize(a), null, "nominatim", null, a.At);

    public OfflineAddress? AsOffline() => Source == Offline ? JsonSerializer.Deserialize<OfflineAddress>(Json) : null;
    public OnlineAddress? AsOnline() => Source == Online ? JsonSerializer.Deserialize<OnlineAddress>(Json) : null;
}

/// <summary>The addresses found for the case's positions and the record each position belongs to, in a database of its own
/// (_reader_geo.db) placed like the text base, never in the evidence database.</summary>
public sealed class GeoStore(string path)
{
    public const string FileName = "_reader_geo.db";
    public string Path => path;
    bool _schema;

    public static GeoStore For(CaseSession s) => new(
        string.Equals(System.IO.Path.GetDirectoryName(s.Tags.Path), s.RootDir, StringComparison.OrdinalIgnoreCase) && s.PackagePath is null
            ? System.IO.Path.Combine(s.RootDir, FileName) : TagStore.LocalPath("geo", s.Tags.Path));

    SqliteConnection Open()
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        con.Open();
        if (_schema) return con;
        _schema = true;
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS lookup(key TEXT, source TEXT, json TEXT, cap INTEGER, version TEXT, distance REAL, at INTEGER,
              PRIMARY KEY(key, source));
            CREATE TABLE IF NOT EXISTS ref(kind TEXT, id TEXT, key TEXT, PRIMARY KEY(kind, id));
            """;
        cmd.ExecuteNonQuery();
        return con;
    }

    // ponytail: one connection per write; a Batch like TextStore's when a lookup saves thousands of points at once
    void Run(string sql, params object?[] values)
    {
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("@p" + i, values[i] ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Saves <paramref name="r"/>, replacing what was saved for its key from the same source.</summary>
    public void Save(AddressRecord r) =>
        Run("INSERT OR REPLACE INTO lookup(key,source,json,cap,version,distance,at) VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)",
            r.Key, r.Source, r.Json, (int?)r.Cap, r.DataVersion, r.DistanceM, r.At.ToUnixTimeMilliseconds());

    /// <summary>Records that the position of <paramref name="r"/> has the rounded key <paramref name="key"/>, replacing an older link.</summary>
    public void Link(GeoRef r, string key) => Run("INSERT OR REPLACE INTO ref(kind,id,key) VALUES(@p0,@p1,@p2)", r.Kind, r.Id, key);

    /// <summary>What was saved for <paramref name="key"/>, offline before online; empty when nothing was.</summary>
    public IReadOnlyList<AddressRecord> Lookup(string key)
    {
        if (!File.Exists(path)) return [];
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT key,source,json,cap,version,distance,at FROM lookup WHERE key=@k ORDER BY source";
        cmd.Parameters.AddWithValue("@k", key);
        using var r = cmd.ExecuteReader();
        var list = new List<AddressRecord>();
        while (r.Read())
            list.Add(new(r.GetString(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : (CapQuality?)r.GetInt32(3), r.GetString(4),
                r.IsDBNull(5) ? null : (double?)r.GetDouble(5), DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(6))));
        return list;
    }

    /// <summary>The rounded key of each linked record of <paramref name="kind"/>, by the record's id.</summary>
    public IReadOnlyDictionary<string, string> Keys(string kind)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!File.Exists(path)) return d;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT id, key FROM ref WHERE kind=@k";
        cmd.Parameters.AddWithValue("@k", kind);
        using var r = cmd.ExecuteReader();
        while (r.Read()) d[r.GetString(0)] = r.GetString(1);
        return d;
    }

    /// <summary>The rounded key linked to the record <paramref name="r"/>, read alone (a selection in a grid); null when none is.</summary>
    public string? KeyOf(GeoRef r)
    {
        if (!File.Exists(path)) return null;
        using var con = Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = "SELECT key FROM ref WHERE kind=@k AND id=@i";
        cmd.Parameters.AddWithValue("@k", r.Kind);
        cmd.Parameters.AddWithValue("@i", r.Id);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Whether an address from <paramref name="source"/> is saved for <paramref name="key"/>.</summary>
    public bool Has(string key, string source) => Lookup(key).Any(r => r.Source == source);
}
