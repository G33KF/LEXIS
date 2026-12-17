using System.IO.Compression;

namespace AleappReader.Core.Tests;

/// <summary>Closing a zip extraction while something still reads it (from Alessio Ferrara's fork): the read in progress
/// finishes, a later one is an IOException (Read gives null), never the zip's ObjectDisposedException.</summary>
public class ExtractionClosedTests : IDisposable
{
    readonly SyntheticCase _c = new();
    public void Dispose() => _c.Dispose();

    string Zip()
    {
        var path = Path.Combine(_c.Root, "ext.zip");
        Directory.CreateDirectory(_c.Root);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var w = new StreamWriter(z.CreateEntry("a/b.txt").Open())) w.Write("hello");
        return path;
    }

    [Fact]
    public void A_read_after_close_is_an_io_error_not_a_crash()
    {
        var x = ExtractionFiles.Open(Zip())!;
        Assert.Equal("hello", x.Read("a/b.txt", s => new StreamReader(s).ReadToEnd()));
        x.Dispose();
        Assert.Null(x.Read("a/b.txt", s => new StreamReader(s).ReadToEnd()));
        Assert.Throws<ExtractionClosedException>(() => x.Open("a/b.txt", s => s.ReadByte()));
    }

    [Fact]
    public void Close_waits_for_the_read_in_progress()
    {
        var x = ExtractionFiles.Open(Zip())!;
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var read = Task.Run(() => x.Read("a/b.txt", s => { reading.Set(); release.Wait(); return new StreamReader(s).ReadToEnd(); }));
        reading.Wait();
        var close = Task.Run(x.Dispose);
        Assert.False(close.Wait(200)); // the zip is not closed under the reader
        release.Set();
        Assert.Equal("hello", read.Result);
        close.Wait();
    }
}
