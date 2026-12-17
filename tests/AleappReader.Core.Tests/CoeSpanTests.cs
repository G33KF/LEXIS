using AleappReader.Core.Coe;

namespace AleappReader.Core.Tests;

/// <summary>Task 81's core: the end a record states, never guessed. Date cells hold epoch seconds, as in the LAVA database.</summary>
public sealed class CoeSpanTests
{
    static ColumnInfo Date(string name) => new(name.ToLowerInvariant().Replace(' ', '_'), name, "datetime");
    static ColumnInfo Text(string name) => new(name.ToLowerInvariant().Replace(' ', '_'), name, "text");
    const long Start = 1_762_682_400;

    [Fact]
    public void An_end_column_after_the_start_is_the_end()
    {
        var cols = new[] { Date("Start Time"), Date("End Time"), Date("Time Added"), Text("Application") };
        object?[] values = [Start, Start + 300, Start + 360, "com.apple.MobileSMS"];
        Assert.Equal(Start + 300, CoeCollector.EndOf(cols, values, Start));
        Assert.Equal(Start + 300, CoeCollector.EndOf([Date("time_start"), Date("time_end")], [Start, Start + 300], Start));
    }

    [Theory]
    [InlineData("Duration", "42", 42)]
    [InlineData("Duration In Secs", "42", 42)]
    [InlineData("Call Duration", "0:01:05", 65)]
    [InlineData("Duration (ms)", "12500", 13)]
    [InlineData("Duration", "12.4", 12)]
    public void A_duration_column_adds_to_the_start(string header, string value, long seconds) =>
        Assert.Equal(Start + seconds, CoeCollector.EndOf([Date("Call Date"), Text(header)], [Start, value], Start));

    [Fact]
    public void No_end_stated_is_no_end()
    {
        Assert.Null(CoeCollector.EndOf([Date("Call Date"), Text("Duration")], [Start, "0"], Start));
        Assert.Null(CoeCollector.EndOf([Date("Call Date"), Text("Duration")], [Start, ""], Start));
        Assert.Null(CoeCollector.EndOf([Date("Timestamp"), Text("Package")], [Start, "com.whatsapp"], Start));
        // an end before the start (the record's first time in the window was its end) is not a span
        Assert.Null(CoeCollector.EndOf([Date("End Time")], [Start - 3600], Start));
        // a word holding "end" is no end column
        Assert.Null(CoeCollector.EndOf([Date("Calendar Date"), Date("Last Sent")], [Start, Start + 3600], Start));
        // a raw value or a time scale is no duration; an unlabelled number over a day is not in seconds (ms written unlabelled)
        Assert.Null(CoeCollector.EndOf([Date("Call Date"), Text("Duration (as stored)")], [Start, "42"], Start));
        Assert.Null(CoeCollector.EndOf([Date("Call Date"), Text("zAddAssetAttr-Video CP Duration Time Scale")], [Start, "600"], Start));
        Assert.Null(CoeCollector.EndOf([Date("Call Date"), Text("Duration")], [Start, "120000"], Start));
        Assert.Equal(Start + 120_000, CoeCollector.EndOf([Date("Call Date"), Text("Duration (s)")], [Start, "120000"], Start));
    }
}
