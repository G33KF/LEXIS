using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>How sure a CAP is: none found, deduced from what is near, or certain from the table.</summary>
public enum CapQuality { Missing, Deduced, Certain }

/// <summary>What a CAP was found from: nothing, the comune's only CAP, the places on the same street, or the nearest locality.</summary>
public enum CapBasis { None, Comune, Places, Locality }

/// <summary>A CAP and how it was found: <see cref="Agreeing"/> of <see cref="Of"/> places, or the <see cref="Locality"/> it was taken from.</summary>
public sealed record CapResult(string? Cap, CapQuality Quality, CapBasis Basis, int Agreeing = 0, int Of = 0, string? Locality = null)
{
    /// <summary>How the CAP was found, in the interface language.</summary>
    public string Describe() => (Quality, Basis) switch
    {
        (CapQuality.Certain, _) => Loc.T("certain: the comune has a single CAP"),
        (CapQuality.Deduced, CapBasis.Comune) => Loc.T("deduced: the comune has a single CAP, but another CAP is at least as near"),
        (CapQuality.Deduced, CapBasis.Places) => Loc.T("deduced from {0} of {1} places on the same street", Agreeing, Of),
        (CapQuality.Deduced, CapBasis.Locality) => Loc.T("deduced from the nearest locality, {0}", Locality),
        _ => Loc.T("missing: no CAP found for this position"),
    };
}

/// <summary>An Overture place near an address: its position, and the street and postcode its source gives.</summary>
public sealed record PlaceAddress(double Lat, double Lon, string Street, string Postcode);

/// <summary>The CAP of an Italian address, from the GeoNames postcode table (cap_it.json, by tools/maps/cap.py) and the
/// Overture places nearby, with how it was found.</summary>
public sealed class CapIt
{
    public const string Source = "GeoNames (CC BY 4.0)", Date = "2026-11-02";
    public const double PlacesRadiusM = 150, PlacesShare = 0.75;
    const double LocalityRadiusM = 5000;

    /// <summary>Official (ISTAT) province names, normalized, that GeoNames writes otherwise. Forlì-Cesena (GeoNames
    /// "Forli") is left out on purpose: the table still gives Cesena 47023, its CAP before 2010 (Forlì and Rimini carry
    /// their 2010 CAPs, Cesena's 47521 and 47522 are absent), which the alias would report as certain.</summary>
    static readonly Dictionary<string, string> ProvinceAlias = new()
    {
        ["bolzano"] = "bolzano bozen",   // "Bolzano/Bozen", cut at "/"
        ["monza e della brianza"] = "monza e brianza",
        ["reggio calabria"] = "reggio di calabria",
    };

    /// <summary>A table row: Place and Province normalized for comparing, Name as GeoNames writes it.</summary>
    sealed record Row(string Cap, string Name, string Place, string Province, double Lat, double Lon);

    static readonly Lazy<CapIt> _default = new(() =>
    {
        using var s = typeof(CapIt).Assembly.GetManifestResourceStream("cap_it.json")!;
        return Parse(s);
    });

    readonly ILookup<string, Row> _byProvince;
    readonly Dictionary<(double, double), int> _capsAt;   // distinct CAPs on each point of the table

    CapIt(List<Row> rows)
    {
        _byProvince = rows.ToLookup(r => r.Province);
        _capsAt = rows.GroupBy(r => (r.Lat, r.Lon)).ToDictionary(g => g.Key, g => g.Select(r => r.Cap).Distinct().Count());
    }

    /// <summary>The table LEXIS carries: GeoNames IT of <see cref="Date"/>.</summary>
    public static CapIt Default => _default.Value;

    /// <summary>A table as tools/maps/cap.py writes it: an array of [CAP, place, province, province code, lat, lon].</summary>
    public static CapIt Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json);
        return new([.. doc.RootElement.EnumerateArray().Select(e => new Row(e[0].GetString()!, e[1].GetString()!,
            Norm(e[1].GetString()), Norm(e[2].GetString()), e[4].GetDouble(), e[5].GetDouble()))]);
    }

    /// <summary>The CAP at a position in the comune and province Overture gives, tried in this order: the comune's only
    /// CAP, certain when the nearest point of the province holds that CAP alone; the CAP of at least
    /// <see cref="PlacesShare"/> of the places on the same street within <see cref="PlacesRadiusM"/>; the comune's only
    /// CAP, deduced; the CAP of the nearest point of the province within 5 km, only for a comune the table does not list and
    /// when that point holds one CAP; else missing.</summary>
    public CapResult Find(string comune, string province, string street, double lat, double lon, IEnumerable<PlaceAddress> places)
    {
        var p = Norm(province);
        var near = _byProvince[ProvinceAlias.GetValueOrDefault(p, p)].Select(r => (Row: r, M: Meters(lat, lon, r.Lat, r.Lon))).OrderBy(x => x.M).ToList();
        var c = Norm(comune);
        var own = near.Where(x => x.Row.Place == c).Select(x => x.Row.Cap).Distinct().ToList();
        var nearest = near.TakeWhile(x => x.M == near[0].M).Select(x => x.Row.Cap).Distinct().ToList();   // none for a NaN position
        var single = own is [var o] ? o : null;
        if (single is not null && nearest is [var n] && n == single) return new(single, CapQuality.Certain, CapBasis.Comune);

        var s = NormStreet(street);
        var votes = places
            .Where(q => s.Length > 0 && NormStreet(q.Street) == s && Meters(lat, lon, q.Lat, q.Lon) <= PlacesRadiusM)
            .Select(q => q.Postcode?.Trim() ?? "")
            .Where(pc => pc.Length == 5 && pc.All(char.IsAsciiDigit))
            .CountBy(pc => pc).OrderByDescending(v => v.Value).ToList();
        var total = votes.Sum(v => v.Value);
        if (total > 0 && votes[0].Value >= PlacesShare * total)   // a share of at least 0.75 is never a tie
            return new(votes[0].Key, CapQuality.Deduced, CapBasis.Places, votes[0].Value, total);

        if (single is not null) return new(single, CapQuality.Deduced, CapBasis.Comune);
        // ponytail: GeoNames puts all the places of a CAP on one point, so the first of them in table order names the locality
        if (own.Count == 0 && near is [var (row, d), ..] && d <= LocalityRadiusM && _capsAt[(row.Lat, row.Lon)] == 1)
            return new(row.Cap, CapQuality.Deduced, CapBasis.Locality, Locality: row.Name);
        return new(null, CapQuality.Missing, CapBasis.None);
    }

    /// <summary>A name as the rule compares it: the part before a "/" (bilingual names), without accents, in lower case,
    /// with each run of other characters as one space.</summary>
    public static string Norm(string? s)
    {
        var b = new StringBuilder();
        foreach (var ch in (s ?? "").Split('/')[0].Normalize(NormalizationForm.FormKD))
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) b.Append(char.ToLowerInvariant(ch));
        return Regex.Replace(b.ToString(), "[^a-z0-9]+", " ").Trim();
    }

    /// <summary>A street as the rule compares it: <see cref="Norm"/>, with a leading "V.", "P.za" or "V.le" written out.</summary>
    public static string NormStreet(string? s)
    {
        var n = Regex.Replace(Norm(s), "^(?:v le|vle) ", "viale ");
        n = Regex.Replace(n, "^(?:p za|pza) ", "piazza ");
        return Regex.Replace(n, "^v ", "via ");
    }

    /// <summary>Equirectangular distance in metres, the one the rule was measured with.</summary>
    static double Meters(double lat1, double lon1, double lat2, double lon2) =>
        double.Hypot((lat1 - lat2) * 111320, (lon1 - lon2) * 111320 * Math.Cos(lat1 * Math.PI / 180));
}
