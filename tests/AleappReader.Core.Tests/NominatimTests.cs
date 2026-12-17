using System.Globalization;

namespace AleappReader.Core.Tests;

public class NominatimTests
{
    static readonly DateTimeOffset T0 = new(2026, 11, 2, 10, 0, 0, TimeSpan.Zero);

    // a reverse answer in Nominatim's jsonv2 shape, for a public square; the ids are made up
    const string Sample = """
        {"place_id":128765432,"licence":"Data © OpenStreetMap contributors, ODbL 1.0. https://osm.org/copyright",
         "osm_type":"way","osm_id":123456789,"lat":"44.4937900","lon":"11.3428400","category":"building","type":"public",
         "place_rank":30,"importance":0.00009,"addresstype":"building","name":"",
         "display_name":"6, Piazza Maggiore, Quartiere Santo Stefano, Bologna, Emilia-Romagna, 40124, Italia",
         "address":{"house_number":"6","road":"Piazza Maggiore","suburb":"Quartiere Santo Stefano","city":"Bologna",
           "county":"Bologna","ISO3166-2-lvl6":"IT-BO","state":"Emilia-Romagna","ISO3166-2-lvl4":"IT-45","postcode":"40124",
           "country":"Italia","country_code":"it"},
         "boundingbox":["44.4935000","44.4941000","11.3424000","11.3433000"]}
        """;

    static List<string> Keys(int n) => [.. Enumerable.Range(0, n).Select(i => GeoKey.Of(44 + i / 1e4, 11.3426))];

    static OnlineAddress Answer(string address) =>
        Nominatim.Parse("""{"display_name":"shown by Nominatim","licence":"ODbL","address":""" + address + "}", "0.0000,0.0000", T0)!;

    [Fact]
    public void A_position_key_is_rounded_to_4_decimals_away_from_zero_whatever_the_culture()
    {
        var culture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("it-IT"); // a decimal comma must not reach the key
            Assert.Equal("44.4939,11.3427", GeoKey.Of(44.49385, 11.34265));         // midpoints go away from zero
            Assert.Equal("-33.8679,-151.2093", GeoKey.Of(-33.86785, -151.20925));   // below zero too
            Assert.Equal("44.4938,11.3426", GeoKey.Of(44.49384999, 11.3426));
            Assert.Equal("44.0100,0.0000", GeoKey.Of(44.01, -0.00004));              // always 4 decimals, never "-0.0000"
            Assert.Equal(GeoKey.Of(44.49381, 11.34261), GeoKey.Of(44.49379, 11.34259)); // about 2 m apart: one key, one request
            Assert.Equal((44.4939, -151.2093), GeoKey.Parse("44.4939,-151.2093"));
            Assert.Throws<FormatException>(() => GeoKey.Parse("44.4939"));
            Assert.Throws<FormatException>(() => GeoKey.Parse("44,4939,11,3427"));
        }
        finally { CultureInfo.CurrentCulture = culture; }
    }

    [Fact]
    public void The_request_carries_only_the_rounded_key_and_the_escaped_language()
    {
        Assert.Equal("https://nominatim.openstreetmap.org/reverse?format=jsonv2&lat=44.4938&lon=11.3426&zoom=18&addressdetails=1&accept-language=it",
            Nominatim.Url("44.4938,11.3426", "it").AbsoluteUri);
        Assert.EndsWith("&lat=-33.8679&lon=-151.2093&zoom=18&addressdetails=1&accept-language=de%26q%3D1",
            Nominatim.Url("-33.8679,-151.2093", "de&q=1").AbsoluteUri);
        Assert.Throws<ArgumentException>(() => Nominatim.Url("44.49385,11.3426", "it")); // not rounded: never sent
        Assert.Equal("LEXIS/1.2.6 (forensic reader)", Nominatim.UserAgent("1.2.6"));
    }

    [Fact]
    public void A_saved_jsonv2_answer_is_read_into_its_fields()
    {
        var a = Nominatim.Parse(Sample, "44.4938,11.3426", T0)!;
        Assert.Equal(new OnlineAddress("44.4938,11.3426", T0, "Piazza Maggiore", "6", "40124", "Bologna", "Bologna", "Emilia-Romagna", "Italia",
            "6, Piazza Maggiore, Quartiere Santo Stefano, Bologna, Emilia-Romagna, 40124, Italia", "way", 123456789,
            "Data © OpenStreetMap contributors, ODbL 1.0. https://osm.org/copyright"), a); // the city, not the suburb
        Assert.Equal("Piazza Maggiore 6, 40124 Bologna (Bologna), Emilia-Romagna", a.Text);
    }

    [Fact]
    public void An_error_answer_is_no_address_and_any_other_shape_is_an_error()
    {
        Assert.Null(Nominatim.Parse("""{"error":"Unable to geocode"}""", "0.0000,0.0000", T0));
        foreach (var bad in new[] { "[]", "\"Bologna\"", "<html>Sign in to the Wi-Fi</html>", "", """{"osm_id":1,"osm_id":2}""" })
            Assert.Throws<InvalidDataException>(() => Nominatim.Parse(bad, "0.0000,0.0000", T0));
    }

    [Fact]
    public void The_place_is_the_first_of_municipality_village_town_city_hamlet_suburb_and_the_text_leaves_out_what_is_missing()
    {
        Assert.Equal("M", Answer("""{"village":"V","town":"T","municipality":"M"}""").Place);
        Assert.Equal("V", Answer("""{"city":"C","village":"V","suburb":"S"}""").Place);
        Assert.Equal("H", Answer("""{"suburb":"S","hamlet":"H"}""").Place);
        Assert.Equal("S", Answer("""{"suburb":"S"}""").Place);
        Assert.Equal("Via Roma, Bologna, Emilia-Romagna", Answer("""{"road":"Via Roma","city":"Bologna","state":"Emilia-Romagna"}""").Text);
        Assert.Equal("Monghidoro (Bologna)", Answer("""{"village":"Monghidoro","county":"Bologna"}""").Text);
        Assert.Equal("shown by Nominatim", Answer("""{"road":"","state":"Emilia-Romagna","country":"Italia"}""").Text); // no road, no place
    }

    [Fact]
    public async Task Requests_are_at_least_a_second_apart_and_the_first_is_not_delayed()
    {
        var f = new FakeNominatim(_ => (200, Sample), 300, 1500, 0, 999); // how long each answer takes, in ms
        var keys = Keys(5);
        Assert.Equal(new NominatimOutcome(5, 5, null), await f.Run(keys));
        Assert.Equal("get", f.Log[0]);
        Assert.Equal(T0, f.SentAt[0]);
        Assert.All(f.SentAt.Zip(f.SentAt.Skip(1)), p => Assert.True(p.Second - p.First >= TimeSpan.FromSeconds(1), $"{p.First:O} -> {p.Second:O}"));
        Assert.Equal(TimeSpan.FromMilliseconds(1500), f.SentAt[2] - f.SentAt[1]); // a slow answer is not waited for again
        Assert.Equal(keys, f.Results.Select(r => r.Key));
        Assert.All(f.Results, r => Assert.NotNull(r.Address));
        Assert.Equal([(1, 5), (2, 5), (3, 5), (4, 5), (5, 5)], f.Reports);
    }

    [Fact]
    public async Task More_than_a_hundred_positions_in_one_run_are_refused_before_anything_is_sent()
    {
        var f = new FakeNominatim(_ => (200, Sample));
        await Assert.ThrowsAsync<ArgumentException>(() => f.Run(Keys(Nominatim.MaxPerRun + 1)));
        Assert.Empty(f.Log);
        await Assert.ThrowsAsync<ArgumentException>(() => f.Run([GeoKey.Of(44, 11.3426), "44.49385,11.3426"]));   // a key that is not rounded, after a good one
        Assert.Empty(f.Log);
        Assert.Equal(new NominatimOutcome(100, 100, null), await new FakeNominatim(_ => (200, Sample)).Run(Keys(Nominatim.MaxPerRun)));
    }

    [Fact]
    public async Task A_429_or_403_stops_the_run_at_that_request_without_retrying()
    {
        foreach (var status in new[] { 429, 403 })
        {
            var f = new FakeNominatim(_ => (status, "Too many requests"));
            Assert.Equal(new NominatimOutcome(1, 0, $"{status}"), await f.Run(Keys(3)));
            Assert.Equal(["get"], f.Log);
            Assert.Empty(f.Results);
        }
    }

    [Fact]
    public async Task A_lost_connection_a_server_error_or_a_page_that_is_not_the_answer_stops_the_run_as_network()
    {
        Func<int, (int, string)>[] answers =
        [
            n => n == 0 ? (200, Sample) : throw new HttpRequestException("No such host is known"),
            n => n == 0 ? (200, Sample) : throw new TaskCanceledException("timed out"), // HttpClient's timeout, not Cancel
            n => n == 0 ? (200, Sample) : (503, "Service Unavailable"),
            n => n == 0 ? (200, Sample) : (200, "<html>Sign in to the Wi-Fi</html>"),
        ];
        foreach (var answer in answers)
        {
            var f = new FakeNominatim(answer);
            Assert.Equal(new NominatimOutcome(2, 1, "network"), await f.Run(Keys(3)));
            Assert.Single(f.Results); // the first point stays
        }
    }

    [Fact]
    public async Task Cancelling_stops_the_run_and_keeps_the_points_already_done()
    {
        using var cts = new CancellationTokenSource();
        var f = new FakeNominatim(_ => { cts.Cancel(); return (200, Sample); });
        Assert.Equal(new NominatimOutcome(1, 1, "cancelled"), await f.Run(Keys(3), cts.Token));
        Assert.Single(f.Results);
    }

    [Fact]
    public async Task A_position_Nominatim_cannot_place_is_reported_without_an_address_and_the_run_goes_on()
    {
        var f = new FakeNominatim(n => (200, n == 0 ? """{"error":"Unable to geocode"}""" : Sample));
        var keys = Keys(2);
        Assert.Equal(new NominatimOutcome(2, 1, null), await f.Run(keys));
        Assert.Equal(keys[0], f.Results[0].Key);
        Assert.Null(f.Results[0].Address);
        Assert.Equal(keys[1], f.Results[1].Address!.Key);
    }

    /// <summary>Nominatim and a clock in memory: answer(n) is the n-th answer, it takes took[n] ms (cycled), and a delay ends up to 15 ms early, as a Windows timer can.</summary>
    sealed class FakeNominatim(Func<int, (int Status, string Body)> answer, params int[] took) : IProgress<(int Done, int Total)>
    {
        static readonly TimeSpan Early = TimeSpan.FromMilliseconds(15);
        public DateTimeOffset Now = T0;
        public readonly List<string> Log = [];
        public readonly List<DateTimeOffset> SentAt = [];
        public readonly List<(string Key, OnlineAddress? Address)> Results = [];
        public readonly List<(int Done, int Total)> Reports = [];

        public void Report((int Done, int Total) value) => Reports.Add(value);

        public Task<NominatimOutcome> Run(IReadOnlyList<string> keys, CancellationToken ct = default) => NominatimRun.Run(keys, "it",
            (url, _) =>
            {
                Log.Add("get");
                SentAt.Add(Now);
                var n = SentAt.Count - 1;
                if (took.Length > 0) Now += TimeSpan.FromMilliseconds(took[n % took.Length]);
                return Task.FromResult(answer(n));
            },
            (d, token) =>
            {
                token.ThrowIfCancellationRequested();
                Log.Add("delay");
                Now += d > Early ? d - Early : d;
                return Task.CompletedTask;
            },
            () => Now, (key, address) => Results.Add((key, address)), this, ct);
    }
}
