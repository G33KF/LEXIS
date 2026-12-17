namespace AleappReader.Core;

/// <summary>What is known of one point's address: the offline and the online answer, kept apart, and the best of them.</summary>
public sealed record AddressAnswer(AddressPoint Point, string Key, OfflineResult? Offline, OnlineAddress? Online)
{
    /// <summary>The best structured answer (online, else offline) lacks the street, the number or the CAP; a deduced CAP
    /// counts as present, and an address only the device gives counts as incomplete.</summary>
    public bool Incomplete => Online is { } on
        ? Blank(on.Road) || Blank(on.HouseNumber) || Blank(on.Postcode)
        : Offline?.Address is not { } off || Blank(off.Street) || Blank(off.Number) || off.Cap.Quality == CapQuality.Missing;

    /// <summary>The online address, else the offline one, else the device's, else empty.</summary>
    public string Best => Online?.Text ?? Offline?.Address?.Text ?? (Blank(Point.Device) ? "" : Point.Device!);

    /// <summary>Where <see cref="Best"/> comes from, in the interface language; empty when there is nothing.</summary>
    public string Tag => Online is not null ? Loc.T("online") : Offline?.Address is not null ? Loc.T("offline") : Blank(Point.Device) ? "" : Loc.T("device");

    static bool Blank(string? s) => string.IsNullOrWhiteSpace(s);
}

/// <summary>"Get address": the offline pass over the points, the keys left for Nominatim, and what is shown of each source.</summary>
public static class AddressLookup
{
    const string Osm = "© OpenStreetMap contributors, ODbL";

    /// <summary>One answer per point, in order: each rounded key is looked up once, at the key's own position, when it has no
    /// offline result saved and a geocoder is given, a found address is saved, and every point's record is linked to its key.</summary>
    public static IReadOnlyList<AddressAnswer> Offline(IReadOnlyList<AddressPoint> points, ReverseGeocoder? geocoder, GeoStore store, DateTimeOffset now)
    {
        var byKey = new Dictionary<string, AddressAnswer>(StringComparer.Ordinal);
        var answers = new List<AddressAnswer>(points.Count);
        foreach (var p in points)
        {
            var key = GeoKey.Of(p.Lat, p.Lon);
            if (p.Ref is { } r) store.Link(r, key);
            if (!byKey.TryGetValue(key, out var answer))
            {
                var saved = store.Lookup(key);
                var kept = saved.FirstOrDefault(s => s.Source == AddressRecord.Offline);
                OfflineResult? offline = kept?.AsOffline() is { } a ? new(a, 1, false) : null;
                if (kept is null && geocoder is not null)
                {
                    var (lat, lon) = GeoKey.Parse(key); // the key's position: its answer never depends on which point came first
                    offline = geocoder.Find(lat, lon);
                    if (offline.Address is { } found) store.Save(AddressRecord.Of(found, key, now));
                }
                byKey[key] = answer = new(p, key, offline, saved.FirstOrDefault(s => s.Source == AddressRecord.Online)?.AsOnline());
            }
            answers.Add(answer with { Point = p });
        }
        return answers;
    }

    /// <summary>The keys of incomplete answers with no online result (or online no-result) saved, each once in point order: the first
    /// <see cref="Nominatim.MaxPerRun"/> to send now, and in Left how many wait for the next run.</summary>
    public static (IReadOnlyList<string> Send, int Left) Pending(IReadOnlyList<AddressAnswer> answers, GeoStore store)
    {
        var keys = answers.Where(a => a.Incomplete).Select(a => a.Key).Distinct(StringComparer.Ordinal)
            .Where(k => !store.Has(k, AddressRecord.Online) && !store.Has(k, AddressRecord.NoOnline)).ToList();
        return (keys.Take(Nominatim.MaxPerRun).ToList(), Math.Max(0, keys.Count - Nominatim.MaxPerRun));
    }

    /// <summary>The fields where the online answer contradicts the offline one ("street", "number", "CAP", "comune"),
    /// compared without accents, case or punctuation; a field one side lacks is not a difference. The comune is compared
    /// only in Italy: Nominatim is asked in Italian, so elsewhere its name can be an Italian exonym of the local one.</summary>
    public static IReadOnlyList<string> Differences(OfflineAddress off, OnlineAddress on)
    {
        List<string> d = [];
        if (Differ(CapIt.NormStreet(off.Street), CapIt.NormStreet(on.Road))) d.Add("street");
        if (Differ(Squash(off.Number is null ? null : off.Number + off.Unit), Squash(on.HouseNumber))) d.Add("number");
        if (Differ(Squash(off.Cap.Cap), Squash(on.Postcode))) d.Add("CAP");
        if (off.Country == "IT" && Differ(CapIt.Norm(off.Comune), CapIt.Norm(on.Place))) d.Add("comune");
        return d;

        // "7/A" is number and unit: the slash only separates (Norm alone would keep "7", as for "Bolzano/Bozen")
        static string Squash(string? s) => CapIt.Norm(s?.Replace('/', ' ')).Replace(" ", "");
        static bool Differ(string a, string b) => a != "" && b != "" && a != b;
    }

    /// <summary>What is shown for one point, each source labelled and never merged: the device's address, then the offline
    /// result (indicative) with its distance, CAP basis, data version and Overture datasets, then the online one with its
    /// date, the rounded coordinate sent, its OSM ids and the differences from the offline result.</summary>
    public static IReadOnlyList<(string Source, string Text)> Lines(string? device, IReadOnlyList<AddressRecord> saved)
    {
        List<(string, string)> lines = [];
        if (!string.IsNullOrWhiteSpace(device)) lines.Add((Loc.T("Device"), device));
        var kept = saved.FirstOrDefault(r => r.Source == AddressRecord.Offline);
        var off = kept?.AsOffline();
        if (off is not null)
            lines.Add((Loc.T("Offline (indicative)"),
                Loc.T("{0} · {1:0} m from the matched address, for {4} · CAP: {2} · data: {3}", off.Text, off.DistanceM, off.Cap.Describe(), kept!.DataVersion, kept.Key)
                + (off.Datasets.Count > 0 ? " · sources: " + string.Join(", ", off.Datasets) : "")));
        if (saved.FirstOrDefault(r => r.Source == AddressRecord.Online)?.AsOnline() is { } on)
        {
            var osm = on.OsmType is { } type && on.OsmId is { } id ? FormattableString.Invariant($" · OSM {type} {id}") : "";
            IReadOnlyList<string> diff = off is null ? [] : Differences(off, on);
            lines.Add((Loc.T("Online"), Loc.T("{0} · looked up {1} for {2}", on.Text, ValueFormatter.ShowTime(on.At), on.Key) + osm + " · " + Osm +
                (diff.Count == 0 ? "" : " · " + Loc.T("differs from the offline result in: {0}", string.Join(", ", diff.Select(Field))))));
        }
        return lines;
    }

    static string Field(string name) => name switch
    {
        "street" => Loc.T("street"),
        "number" => Loc.T("house number"),
        "comune" => Loc.T("comune"),
        _ => name, // CAP: the Italian name in every language
    };

    /// <summary>The attribution lines of the sources behind <paramref name="used"/>, each once: Overture with ANNCSU,
    /// GeoNames and every address dataset seen for offline results, OpenStreetMap for online ones.</summary>
    public static IReadOnlyList<string> Attributions(IEnumerable<AddressRecord> used)
    {
        var records = used.ToList();
        var sources = records.Select(r => r.Source).ToHashSet(StringComparer.Ordinal);
        List<string> lines = [];
        if (sources.Contains(AddressRecord.Offline)) lines.AddRange([Overture.Attribution, CapIt.Source]);
        lines.AddRange(records.Select(r => r.AsOffline()).OfType<OfflineAddress>().SelectMany(a => a.Datasets)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(d => "Overture addresses dataset: " + d));
        if (sources.Contains(AddressRecord.Online)) lines.Add(Osm);
        return lines;
    }
}
