using System.IO.Compression;
using AleappReader.Core;
using Xunit;

namespace AleappReader.Core.Tests;

public class MediaMetadataTests
{
    /// <summary>A JPEG holding only an EXIF block with Make "Acme" and Model "X1".</summary>
    static byte[] Jpeg()
    {
        var tiff = new List<byte> { (byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0, 2, 0 };
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(int v) { U16(v & 0xFFFF); U16(v >> 16); }
        U16(0x010F); U16(2); U32(5); U32(38);                  // Make, ASCII, 5 bytes at offset 38
        U16(0x0110); U16(2); U32(3); tiff.AddRange("X1\0\0"u8.ToArray()); // Model, ASCII, inline
        U32(0);
        tiff.AddRange("Acme\0"u8.ToArray());
        var app1 = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        var len = app1.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(len >> 8), (byte)len, .. app1, 0xFF, 0xD9];
    }

    [Fact]
    public void Exif_tags_are_read_with_a_summary_first()
    {
        var tags = MediaMetadata.Read(new MemoryStream(Jpeg()));
        Assert.Equal(new MediaMetadata.Tag("Summary", "Camera", "Acme X1"), tags[0]);
        Assert.Contains(new MediaMetadata.Tag("Exif IFD0", "Make", "Acme"), tags);
        Assert.Contains(new MediaMetadata.Tag("Exif IFD0", "Model", "X1"), tags);
        Assert.DoesNotContain(tags, t => t.Group == "File");
    }

    [Fact]
    public void Bytes_that_are_no_media_give_nothing() => Assert.Empty(MediaMetadata.Read(new MemoryStream("not a picture"u8.ToArray())));

    /// <summary>A JPEG holding only an EXIF block whose GPS IFD gives a position as degrees, minutes and seconds.</summary>
    static byte[] GpsJpeg(char latRef, (uint N, uint D)[] lat, char lonRef, (uint N, uint D)[] lon)
    {
        var tiff = new List<byte> { (byte)'I', (byte)'I', 0x2A, 0, 8, 0, 0, 0 };
        void U16(int v) { tiff.Add((byte)v); tiff.Add((byte)(v >> 8)); }
        void U32(uint v) { U16((int)(v & 0xFFFF)); U16((int)(v >> 16)); }
        void Entry(int tag, int type, uint count, uint value) { U16(tag); U16(type); U32(count); U32(value); }
        U16(1); Entry(0x8825, 4, 1, 26); U32(0);                   // IFD0 at 8: only the GPS IFD pointer, to offset 26
        U16(4);                                                    // GPS IFD at 26: refs inline ("N\0"), rationals at 80 and 104
        Entry(1, 2, 2, latRef); Entry(2, 5, 3, 80); Entry(3, 2, 2, lonRef); Entry(4, 5, 3, 104);
        U32(0);
        foreach (var (n, d) in lat.Concat(lon)) { U32(n); U32(d); }
        var app1 = "Exif\0\0"u8.ToArray().Concat(tiff).ToArray();
        var len = app1.Length + 2;
        return [0xFF, 0xD8, 0xFF, 0xE1, (byte)(len >> 8), (byte)len, .. app1, 0xFF, 0xD9];
    }

    // made-up position: 44°29'37.68" and 11°20'19.32", that is 44.4938, 11.3387
    static readonly (uint N, uint D)[] Lat = [(44, 1), (29, 1), (3768, 100)], Lon = [(11, 1), (20, 1), (1932, 100)], Zero = [(0, 1), (0, 1), (0, 1)];

    [Fact]
    public void A_picture_GPS_position_is_read_as_signed_degrees()
    {
        var ne = MediaMetadata.Gps(new MemoryStream(GpsJpeg('N', Lat, 'E', Lon)))!.Value;
        Assert.Equal(44.4938, ne.Lat, 9);
        Assert.Equal(11.3387, ne.Lon, 9);
        var sw = MediaMetadata.Gps(new MemoryStream(GpsJpeg('S', Lat, 'W', Lon)))!.Value;
        Assert.Equal(-44.4938, sw.Lat, 9);
        Assert.Equal(-11.3387, sw.Lon, 9);
    }

    [Fact]
    public void A_picture_read_from_a_stream_that_cannot_seek_gives_its_GPS_position()
    {
        // as a zip or tar.gz member is read: decompressed as it goes, no seeking
        var gz = new MemoryStream();
        using (var z = new GZipStream(gz, CompressionLevel.Fastest, true)) z.Write(GpsJpeg('N', Lat, 'E', Lon));
        gz.Position = 0;
        using var s = new GZipStream(gz, CompressionMode.Decompress);
        Assert.False(s.CanSeek);
        var at = MediaMetadata.Gps(s)!.Value;
        Assert.Equal(44.4938, at.Lat, 9);
        Assert.Equal(11.3387, at.Lon, 9);
    }

    [Fact]
    public void A_picture_without_a_usable_GPS_position_gives_none()
    {
        Assert.Null(MediaMetadata.Gps(new MemoryStream(Jpeg())));                                           // EXIF without GPS
        Assert.Null(MediaMetadata.Gps(new MemoryStream(GpsJpeg('N', Zero, 'E', Zero))));                     // 0,0: an unset position
        Assert.Null(MediaMetadata.Gps(new MemoryStream(GpsJpeg('N', [(44, 0), (0, 1), (0, 1)], 'E', Lon)))); // 44/0: not finite
        Assert.Null(MediaMetadata.Gps(new MemoryStream("not a picture"u8.ToArray())));
    }
}
