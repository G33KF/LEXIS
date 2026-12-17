using System.Text;
using System.Text.Json;

namespace AleappReader.Core.Tests;

public class CapItTests
{
    // An invented table in the shape tools/maps/cap.py writes: [CAP, place, province, province code, lat, lon].
    // Frazione's point is 1.1 km north of Villa's; Monte's is 3.3 km north of Città's three CAPs, which share one point.
    const string Table = """
        [["40010","Borgo","Alfa","AA",44.0,11.0],
         ["40020","Villa","Alfa","AA",44.1,11.1],
         ["40021","Frazione","Alfa","AA",44.11,11.1],
         ["40050","Monte","Alfa","AA",44.33,11.3],
         ["40121","Città","Alfa","AA",44.3,11.3],
         ["40122","Città","Alfa","AA",44.3,11.3],
         ["40123","Città","Alfa","AA",44.3,11.3],
         ["50010","Sant'Angelo/St. Engel","Beta","BB",45.0,12.0]]
        """;

    static readonly CapIt Cap = CapIt.Parse(new MemoryStream(Encoding.UTF8.GetBytes(Table)));

    [Fact]
    public void The_only_cap_of_a_comune_is_certain_when_the_nearest_point_of_the_province_has_it_too()
    {
        Assert.Equal(new CapResult("40010", CapQuality.Certain, CapBasis.Comune), Cap.Find("BORGO", "alfa", "Via Roma", 44.0001, 11.0, []));
        Assert.Equal(new CapResult("50010", CapQuality.Certain, CapBasis.Comune), Cap.Find("Sant'Àngelo", "Beta", "", 45.0, 12.0, []));
        Assert.Equal("sant angelo", CapIt.Norm("Sant'Àngelo/St. Engel"));   // the part before "/"
        Assert.Equal("forli cesena", CapIt.Norm("FORLÌ-Cesena"));
    }

    [Fact]
    public void Near_a_locality_with_another_cap_the_places_decide_and_else_the_comune_cap_is_only_deduced()
    {
        // 111 m from Frazione (40021), 1 km from Villa (40020)
        PlaceAddress[] po = [new(44.1095, 11.1, "V. Po", "40021"), new(44.1085, 11.1, "V. Po", "40021"), new(44.109, 11.1005, "Via Po", "40021")];
        Assert.Equal(new CapResult("40021", CapQuality.Deduced, CapBasis.Places, 3, 3), Cap.Find("Villa", "Alfa", "Via Po", 44.109, 11.1, po));
        Assert.Equal(new CapResult("40020", CapQuality.Deduced, CapBasis.Comune), Cap.Find("Villa", "Alfa", "Via Po", 44.109, 11.1, []));
    }

    [Fact]
    public void Places_on_the_same_street_within_150_m_give_a_deduced_cap_when_three_quarters_agree()
    {
        PlaceAddress[] places =
        [
            new(44.3005, 11.3, "V. dell'Indipendenza", "40121"),
            new(44.2995, 11.3, "V. dell'Indipendenza", "40121"),
            new(44.3, 11.3008, "Via dell'Indipendenza", "40121"),
            new(44.3, 11.3, "Via dell'Indipendenza", "40122"),
            new(44.3, 11.3, "Via Rizzoli", "40123"),              // another street
            new(44.302, 11.3, "Via dell'Indipendenza", "40123"),  // 223 m away
            new(44.3, 11.3, "Via dell'Indipendenza", "4012"),     // not a CAP
            new(44.3, 11.3, "Via dell'Indipendenza", ""),
        ];
        Assert.Equal(new CapResult("40121", CapQuality.Deduced, CapBasis.Places, 3, 4), Cap.Find("Città", "Alfa", "Via dell'Indipendenza", 44.3, 11.3, places));
        Assert.Equal(new CapResult(null, CapQuality.Missing, CapBasis.None), Cap.Find("Città", "Alfa", "", 44.3, 11.3, [new(44.3, 11.3, "", "40121")]));   // no street, no vote
    }

    [Fact]
    public void A_tie_or_a_share_below_three_quarters_falls_back_to_the_next_rule()
    {
        PlaceAddress[] tie = [new(44.3, 11.3, "Via Rizzoli", "40121"), new(44.3, 11.3, "Via Rizzoli", "40121"), new(44.3, 11.3, "Via Rizzoli", "40122"), new(44.3, 11.3, "Via Rizzoli", "40122")];
        Assert.Equal(new CapResult(null, CapQuality.Missing, CapBasis.None), Cap.Find("Città", "Alfa", "Via Rizzoli", 44.3, 11.3, tie));
        PlaceAddress[] twoOfThree = [new(44.109, 11.1, "Via Po", "40021"), new(44.109, 11.1, "Via Po", "40021"), new(44.109, 11.1, "Via Po", "40020")];
        Assert.Equal(new CapResult("40020", CapQuality.Deduced, CapBasis.Comune), Cap.Find("Villa", "Alfa", "Via Po", 44.109, 11.1, twoOfThree));
    }

    [Fact]
    public void The_nearest_locality_within_5_km_gives_its_cap_when_no_other_cap_shares_its_point()
    {
        var monte = new CapResult("40050", CapQuality.Deduced, CapBasis.Locality, Locality: "Monte");
        Assert.Equal(new CapResult(null, CapQuality.Missing, CapBasis.None), Cap.Find("Città", "Alfa", "", 44.325, 11.3, []));  // 557 m from Monte, but Città is in the table
        Assert.Equal(monte, Cap.Find("Altrove", "Alfa", "", 44.33, 11.31, []));    // a comune the table does not list
        Assert.Equal(new CapResult(null, CapQuality.Missing, CapBasis.None), Cap.Find("Altrove", "Alfa", "", 44.3001, 11.3, []));   // the nearest point holds Città's three CAPs
        Assert.Equal(CapQuality.Missing, Cap.Find("Altrove", "Alfa", "", 44.40, 11.3, []).Quality);  // Monte is 7.8 km away
        Assert.Equal(CapQuality.Missing, Cap.Find("Monte", "Gamma", "", 44.33, 11.3, []).Quality);   // another province
    }

    [Fact]
    public void A_city_with_many_caps_on_one_point_and_no_places_has_no_cap()
    {
        // the comune is in the table with three CAPs, and its nearest point holds all three
        Assert.Equal(new CapResult(null, CapQuality.Missing, CapBasis.None), Cap.Find("Citta", "Alfa", "Via Rizzoli", 44.3001, 11.3, []));
    }

    [Theory]
    [InlineData("V. Roma", "via roma")]
    [InlineData("V.le Aldo Moro", "viale aldo moro")]
    [InlineData("Vle Aldo Moro", "viale aldo moro")]
    [InlineData("P.za Maggiore", "piazza maggiore")]
    [InlineData("Pza Maggiore", "piazza maggiore")]
    [InlineData("Via dell'Indipendenza", "via dell indipendenza")]
    [InlineData("Viale Roma", "viale roma")]
    [InlineData("Vicolo Bolognetti", "vicolo bolognetti")]
    [InlineData("Laubengasse/Via Portici", "laubengasse")]
    [InlineData("  ", "")]
    [InlineData(null, "")]
    public void Streets_compare_without_accents_case_punctuation_or_abbreviations(string? street, string expected) =>
        Assert.Equal(expected, CapIt.NormStreet(street));

    [Fact]
    public void Each_way_a_cap_is_found_is_described_in_words()
    {
        Assert.Equal("certain: the comune has a single CAP", new CapResult("40010", CapQuality.Certain, CapBasis.Comune).Describe());
        Assert.Equal("deduced: the comune has a single CAP, but another CAP is at least as near", new CapResult("40020", CapQuality.Deduced, CapBasis.Comune).Describe());
        Assert.Equal("deduced from 7 of 8 places on the same street", new CapResult("40121", CapQuality.Deduced, CapBasis.Places, 7, 8).Describe());
        Assert.Equal("deduced from the nearest locality, Monte", new CapResult("40050", CapQuality.Deduced, CapBasis.Locality, Locality: "Monte").Describe());
        Assert.Equal("missing: no CAP found for this position", new CapResult(null, CapQuality.Missing, CapBasis.None).Describe());
    }

    [Fact]
    public void The_embedded_geonames_table_lists_40121_among_the_caps_of_bologna_and_default_reads_it()
    {
        using var s = typeof(CapIt).Assembly.GetManifestResourceStream("cap_it.json")!;
        using var doc = JsonDocument.Parse(s);
        var rows = doc.RootElement.EnumerateArray().ToList();
        Assert.InRange(rows.Count, 18000, 19000);
        var bologna = rows.Where(r => r[1].GetString() == "Bologna" && r[2].GetString() == "Bologna").Select(r => r[0].GetString()).ToList();
        Assert.Contains("40121", bologna);
        Assert.True(bologna.Count > 10);
        Assert.Equal(new CapResult(null, CapQuality.Missing, CapBasis.None), CapIt.Default.Find("Bologna", "Bologna", "", 44.4938, 11.3387, []));
        Assert.Equal(new CapResult("40026", CapQuality.Certain, CapBasis.Comune), CapIt.Default.Find("Imola", "Bologna", "", 44.3592, 11.7132, []));
    }

    [Fact]
    public void Official_province_names_that_geonames_writes_otherwise_find_their_rows()
    {
        Assert.Equal(new CapResult("39100", CapQuality.Certain, CapBasis.Comune), CapIt.Default.Find("Bolzano", "Bolzano/Bozen", "", 46.4907, 11.3398, []));
        Assert.Equal(new CapResult("20900", CapQuality.Certain, CapBasis.Comune), CapIt.Default.Find("Monza", "Monza e della Brianza", "", 45.5801, 9.2725, []));
        Assert.Equal(new CapResult("89018", CapQuality.Certain, CapBasis.Comune), CapIt.Default.Find("Villa San Giovanni", "Reggio Calabria", "", 38.2199, 15.6369, []));
        // not Forlì-Cesena: the table's 47023 for Cesena predates its 2010 CAPs and would come out certain
        Assert.Equal(CapQuality.Missing, CapIt.Default.Find("Cesena", "Forlì-Cesena", "", 44.1391, 12.2431, []).Quality);
    }
}
