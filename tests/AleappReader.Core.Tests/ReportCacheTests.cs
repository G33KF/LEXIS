using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>Statistics and the timeline index are worked out once and kept with the report (ReportCache).</summary>
public sealed class ReportCacheTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() { SqliteConnection.ClearAllPools(); _c.Dispose(); }

    [Fact]
    public void Statistics_are_kept_with_the_report_and_read_back_until_it_changes()
    {
        CaseStatistics first;
        using (var s = CaseSession.Open(_c.Report))
        {
            first = Statistics.Of(s).Result;
            _ = Statistics.UserEvents(s).Result;
            Assert.True(File.Exists(ReportCache.PathOf(s, "stats")));
            Assert.True(File.Exists(ReportCache.PathOf(s, "activity")));
        }
        using (var s = CaseSession.Open(_c.Report))
        {
            var kept = ReportCache.Read(s, "stats", ReportCache.ReadJson<CaseStatistics>);
            Assert.NotNull(kept);
            Assert.Equal(first.Interactions, kept.Interactions);
            Assert.Equal(first.Positions.Select(p => (p.Name, p.Points.Count)), kept.Positions.Select(p => (p.Name, p.Points.Count)));
            Assert.Equal(first.Positions[0].Points, kept.Positions[0].Points);
            Assert.Equal(4, Statistics.Activity(Statistics.UserEvents(s).Result.SelectMany(e => e.Epochs)).Total);
            // the report's database changed: the kept figures are not of it any more
            File.SetLastWriteTimeUtc(s.DbPath, File.GetLastWriteTimeUtc(s.DbPath).AddMinutes(1));
            Assert.Null(ReportCache.Read(s, "stats", ReportCache.ReadJson<CaseStatistics>));
        }
    }

    [Fact]
    public void The_timeline_index_is_kept_and_a_new_session_reads_the_same_events()
    {
        (long Total, long[] Epochs, string[] Kinds) Page(CaseSession s)
        {
            var (total, ev) = Timeline.Query(s, 0, 50);
            return (total, ev.Select(e => e.Epoch).ToArray(), ev.Select(e => $"{e.Activity}|{e.EventType}|{e.RowId}").ToArray());
        }
        (long, long[], string[]) built;
        using (var s = CaseSession.Open(_c.Report))
        {
            built = Page(s);
            Assert.True(File.Exists(ReportCache.PathOf(s, "timeline")));
        }
        using (var s = CaseSession.Open(_c.Report))
        {
            var read = Page(s);
            Assert.Equal(built.Item1, read.Total);
            Assert.Equal(built.Item2, read.Epochs);
            Assert.Equal(built.Item3, read.Kinds);
        }
    }

    [Fact]
    public void A_damaged_cache_file_is_worked_out_again()
    {
        using var s = CaseSession.Open(_c.Report);
        Directory.CreateDirectory(Path.GetDirectoryName(ReportCache.PathOf(s, "timeline"))!);
        File.WriteAllBytes(ReportCache.PathOf(s, "timeline"), [1, 2, 3, 4]);
        Assert.True(Timeline.Count(s) > 0);
    }
}

/// <summary>A chat message's direction is not known when its cell says neither sent nor received (values seen on real reports).</summary>
public sealed class ChatDirectionTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("Unknown", true)]
    [InlineData("Other (record type 20)", true)]
    [InlineData("Incoming", false)]
    [InlineData("Received", false)]
    [InlineData("0", false)]
    [InlineData("Failed", false)]
    public void Direction_cells_saying_neither_sent_nor_received(string cell, bool unknown) =>
        Assert.Equal(unknown, ConversationBuilder.NoDirection(cell));
}
