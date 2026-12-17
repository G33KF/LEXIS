using AleappReader.Core;

namespace AleappReader.Core.Tests;

public class VideoFramesTests
{
    static double[] Secs(IReadOnlyList<TimeSpan> t) => [.. t.Select(x => Math.Round(x.TotalSeconds, 3))];

    [Fact]
    public void Every_ten_percent_takes_the_middle_of_each_stretch()
    {
        var (t, capped) = VideoFrames.Times(TimeSpan.FromSeconds(100), 10, null, 30);
        Assert.Equal([5, 15, 25, 35, 45, 55, 65, 75, 85, 95], Secs(t));
        Assert.False(capped);
    }

    [Fact]
    public void Every_n_seconds_and_the_cap()
    {
        Assert.Equal([15, 45, 75], Secs(VideoFrames.Times(TimeSpan.FromSeconds(100), null, 30, 30).Times));
        var (t, capped) = VideoFrames.Times(TimeSpan.FromSeconds(1000), null, 2, 30);
        Assert.Equal(30, t.Count);
        Assert.True(capped);
        Assert.Equal(t.OrderBy(x => x), t);
        Assert.Equal([1.5], Secs(VideoFrames.Times(TimeSpan.FromSeconds(3), null, 5, 30).Times));
    }

    [Fact]
    public void The_duration_is_read_from_what_ffmpeg_prints()
    {
        Assert.Equal(TimeSpan.FromSeconds(62.5), VideoFrames.Duration("  Duration: 00:01:02.50, start: 0.000000"));
        Assert.Null(VideoFrames.Duration("Invalid data found when processing input"));
    }

    /// <summary>What an iPhone's HDR video looks like to ffmpeg: the codecs of its streams, the pixel format left out.</summary>
    [Fact]
    public void The_codecs_are_read_from_what_ffmpeg_prints()
    {
        const string probe = """
              Stream #0:0[0x1](und): Video: hevc (Main 10) (hvc1 / 0x31637668), yuv420p10le(tv, bt2020nc/bt2020/arib-std-b67), 1920x1080, 30 fps
              Stream #0:1[0x2](und): Audio: aac (LC) (mp4a / 0x6134706D), 44100 Hz, stereo, fltp, 160 kb/s (default)
              Stream #0:2[0x3](und): Data: none (mebx / 0x7862656D), 0 kb/s (default)
            """;
        Assert.Equal("hevc (Main 10) (hvc1 / 0x31637668); aac (LC) (mp4a / 0x6134706D)", VideoFrames.Codecs(probe));
        Assert.Null(VideoFrames.Codecs("Invalid data found when processing input"));
    }

    /// <summary>LEAPP names a report copy ".None" when it cannot tell the type: the player gets a copy named for its
    /// content, read-only, the same bytes; a file already named for a player is handed over as it is.</summary>
    [Fact]
    public void A_video_LEAPP_named_None_is_played_from_a_copy_named_for_its_content()
    {
        static byte[] Box(string type, string brand) => [0, 0, 0, 20, .. "ftyp"u8.ToArray(), .. System.Text.Encoding.ASCII.GetBytes(brand), 0, 0, 0, 0, .. System.Text.Encoding.ASCII.GetBytes(type)];
        Assert.Equal(".mov", MediaRef.PlayableExtension(Box("qt  ", "qt  ")));
        Assert.Equal(".mp4", MediaRef.PlayableExtension(Box("isom", "isom")));
        Assert.Equal(".mov", MediaRef.PlayableExtension([0, 0, 0, 8, .. "wide"u8.ToArray(), 0, 0, 0, 8]));
        Assert.Null(MediaRef.PlayableExtension("not a video at all"u8));

        var dir = Directory.CreateTempSubdirectory("lexis-play-");
        try
        {
            var bytes = Box("qt  ", "qt  ");
            var none = Path.Combine(dir.FullName, "abc.None");
            File.WriteAllBytes(none, bytes);
            var m = new MediaRef("1", "IMG_0001.MOV", "video/quicktime", null, "media/abc.None", none, "m", "a");
            var copy = m.PlayableFile();
            Assert.EndsWith("abc.mov", copy);
            Assert.NotEqual(none, copy);
            Assert.Equal(bytes, File.ReadAllBytes(copy));
            Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal(copy, m.PlayableFile());

            var mp4 = Path.Combine(dir.FullName, "def.mp4");
            File.WriteAllBytes(mp4, bytes);
            Assert.Equal(mp4, (m with { FullPath = mp4 }).PlayableFile());
        }
        finally { dir.Delete(true); }
    }

    /// <summary>The bundled ffmpeg on a synthetic H.264 + AAC clip of 4 s (FFmpeg's testsrc and sine): duration, 10 frames, the audio track.</summary>
    [Fact]
    public async Task The_bundled_ffmpeg_reads_an_h264_video()
    {
        var ff = WhisperCpp.BundledFfmpeg!;
        var video = Path.Combine(AppContext.BaseDirectory, "Fixtures", "testsrc-4s.mp4");
        var d = await VideoFrames.DurationOf(ff, video, default);
        Assert.Equal(TimeSpan.FromSeconds(4), d);
        Assert.StartsWith("h264", await VideoFrames.CodecsOf(ff, video, default));
        var dir = Directory.CreateTempSubdirectory("lexis-frames-");
        try
        {
            var frames = await VideoFrames.Extract(ff, video, VideoFrames.Times(d!.Value, 10, null, 30).Times, dir.FullName, default);
            Assert.Equal(10, frames.Count);
            Assert.All(frames, f => Assert.Equal([0xFF, 0xD8], File.ReadAllBytes(f.File)[..2]));
            var wav = Path.Combine(dir.FullName, "a.wav");
            await WhisperCpp.ToWav(ff, video, wav, default);
            Assert.True(new FileInfo(wav).Length > 100_000);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void The_timeline_puts_frames_and_speech_in_time_order()
    {
        var s = VideoFrames.Timeline([(TimeSpan.FromSeconds(15), "a car\nat night"), (TimeSpan.FromSeconds(5), "a street")],
                                     [(TimeSpan.FromSeconds(7), "hello")]);
        Assert.Equal("00:05 — a street\n00:07 🗣 \"hello\"\n00:15 — a car at night", s);
    }
}
