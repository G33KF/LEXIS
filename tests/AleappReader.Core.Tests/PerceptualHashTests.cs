namespace AleappReader.Core.Tests;

/// <summary>Task 84: the perceptual hash keeps a re-encoded or re-lit copy close and tells a different image apart.</summary>
public sealed class PerceptualHashTests
{
    const int S = PerceptualHash.Side;

    static byte[] Image(Func<int, int, double> f) =>
        [.. Enumerable.Range(0, S * S).Select(i => (byte)Math.Clamp(Math.Round(f(i % S, i / S)), 0, 255))];

    // a photo-like scene: a coarse grid of random levels (60..200, so a change of brightness and contrast is not clipped)
    // smoothly interpolated, with energy in every low frequency, as a photograph has (smooth sinusoids leave most of the
    // 64 coefficients near zero, where the rounding to grey levels flips them)
    static readonly double[,] Grid = MakeGrid();
    static double[,] MakeGrid()
    {
        var rnd = new Random(1);
        var g = new double[9, 9];
        for (var i = 0; i < 9; i++) for (var j = 0; j < 9; j++) g[i, j] = 60 + rnd.Next(141);
        return g;
    }
    static double Scene(int x, int y)
    {
        double gx = x / 4.0, gy = y / 4.0;
        int i = (int)gx, j = (int)gy;
        double fx = gx - i, fy = gy - j;
        return Grid[j, i] * (1 - fx) * (1 - fy) + Grid[j, i + 1] * fx * (1 - fy) + Grid[j + 1, i] * (1 - fx) * fy + Grid[j + 1, i + 1] * fx * fy;
    }

    [Fact]
    public void Brightness_and_contrast_do_not_change_it()
    {
        var a = PerceptualHash.Of(Image(Scene));
        // only the rounding to grey levels can move a coefficient across the median
        Assert.InRange(PerceptualHash.Distance(a, PerceptualHash.Of(Image((x, y) => 0.8 * Scene(x, y) + 20))), 0, 2);
    }

    [Fact]
    public void A_noisy_copy_is_similar_a_different_image_is_not()
    {
        var a = PerceptualHash.Of(Image(Scene));
        var rnd = new Random(7);
        var noisy = Image((x, y) => Scene(x, y) + rnd.Next(-6, 7));
        Assert.InRange(PerceptualHash.Distance(a, PerceptualHash.Of(noisy)), 0, PerceptualHash.SimilarMax);
        var other = Image((x, y) => (x / 4 + y / 4) % 2 == 0 ? 30 : 220);
        Assert.True(PerceptualHash.Distance(a, PerceptualHash.Of(other)) > 20);
        var mirrored = Image((x, y) => Scene(S - 1 - x, y));
        Assert.True(PerceptualHash.Distance(a, PerceptualHash.Of(mirrored)) > PerceptualHash.SimilarMax);
    }

    [Fact]
    public void Only_32x32_is_read() => Assert.Throws<ArgumentException>(() => PerceptualHash.Of(new byte[10]));

    [Fact]
    public void A_hash_is_computed_once_and_kept_an_undecodable_image_too()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "a.jpg"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(dir, "b.jpg"), [4]);
            MediaRef M(string f) => new(f, f, "image/jpeg", null, null, Path.Combine(dir, f), "m", "x");
            var calls = 0;
            byte[]? Decode(Stream s) { calls++; return s.Length == 3 ? Image(Scene) : null; }
            var store = new PerceptualHash.HashStore(Path.Combine(dir, "h.tsv"));
            var a = store.Of(M("a.jpg"), Decode);
            Assert.Equal(PerceptualHash.Of(Image(Scene)), a);
            Assert.Null(store.Of(M("b.jpg"), Decode));
            store.Save();
            var again = new PerceptualHash.HashStore(Path.Combine(dir, "h.tsv"));
            Assert.Equal(a, again.Of(M("a.jpg"), Decode));
            Assert.Null(again.Of(M("b.jpg"), Decode));
            Assert.Equal(2, calls);
        }
        finally { Directory.Delete(dir, true); }
    }
}
