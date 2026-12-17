namespace AleappReader.Core.Tests;

public class FileFiltersTests
{
    [Theory]
    [InlineData("", "MB", null)]
    [InlineData("  ", "KB", null)]
    [InlineData("abc", "KB", null)]
    [InlineData("-1", "KB", null)]
    [InlineData("0", "B", 0L)]
    [InlineData("100", "KB", 102_400L)]
    [InlineData("1,5", "MB", 1_572_864L)]
    [InlineData("1.5", "MB", 1_572_864L)]
    [InlineData("2", "GB", 2_147_483_648L)]
    public void Bytes_reads_a_number_in_its_unit(string text, string unit, long? bytes) =>
        Assert.Equal(bytes, FileFilters.Bytes(text, unit));

    [Fact]
    public void Validity_tells_empty_from_wrong()
    {
        Assert.True(FileFilters.IsValid(""));
        Assert.True(FileFilters.IsValid("3"));
        Assert.False(FileFilters.IsValid("3x"));
        Assert.False(FileFilters.IsValid("-2"));
    }

    [Fact]
    public void A_range_includes_both_ends_and_an_empty_end_is_open()
    {
        Assert.True(FileFilters.InRange(5, null, null));
        Assert.True(FileFilters.InRange(-1, null, null));   // no range: a file of unknown size stays
        Assert.False(FileFilters.InRange(-1, 0, null));     // a range: a size not known is not in it
        Assert.True(FileFilters.InRange(100, 100, 200));
        Assert.True(FileFilters.InRange(200, 100, 200));
        Assert.False(FileFilters.InRange(201, 100, 200));
        Assert.True(FileFilters.InRange(long.MaxValue, 100, null));
        Assert.False(FileFilters.InRange(99, 100, null));
    }

    [Fact]
    public void Each_preset_reads_as_a_valid_range()
    {
        foreach (var (_, from, to, unit) in FileFilters.Presets)
        {
            Assert.True(FileFilters.IsValid(from) && FileFilters.IsValid(to));
            Assert.Contains(unit, FileFilters.Units);
            Assert.True(FileFilters.Bytes(from, unit) is not null || FileFilters.Bytes(to, unit) is not null);
        }
        Assert.Equal(1_048_576L, FileFilters.Bytes(FileFilters.Presets[1].To, FileFilters.Presets[1].Unit)); // 100 KB – 1 MB ends at 1 MB
    }

    [Theory]
    [InlineData("IMG_0001.JPG", "jpg")]
    [InlineData("1.pic_thum", "pic_thum")]
    [InlineData("archive.tar.gz", "gz")]
    [InlineData("README", "")]
    [InlineData(null, "")]
    public void Extension_is_lower_case_without_the_dot(string? name, string ext) =>
        Assert.Equal(ext, FileFilters.ExtensionOf(name));
}
