namespace AleappReader.Core.Tests;

/// <summary>What ALEAPP or iLEAPP is told about hashing: nothing when the examiner leaves it off (the files' times are
/// recorded on every run), --hash and the algorithm chosen otherwise.</summary>
public class ExtractionArgsTests
{
    static ExtractionOptions O(string? hash) => new("zip", @"C:\in.zip", @"C:\out", null, null, null, null, hash);

    [Fact]
    public void Without_a_hash_no_hash_argument_is_passed() =>
        Assert.Equal(["-t", "zip", "-i", @"C:\in.zip", "-o", @"C:\out"], ExtractionRunner.LeappArgs(O(null)));

    [Theory]
    [InlineData("md5")]
    [InlineData("sha1")]
    [InlineData("sha256")]
    public void The_algorithm_chosen_follows_hash(string hash) =>
        Assert.Equal(["-t", "zip", "-i", @"C:\in.zip", "-o", @"C:\out", "--hash", hash], ExtractionRunner.LeappArgs(O(hash)));

    [Fact]
    public void An_unknown_algorithm_is_refused() =>
        Assert.Throws<ArgumentException>(() => ExtractionRunner.LeappArgs(O("crc32")));
}
