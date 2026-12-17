using System.Buffers.Binary;
using System.Text;

namespace AleappReader.Core;

/// <summary>A point feature of a vector tile: its position in tile units (0 to the layer's extent, from the top left) and its tags.</summary>
public sealed record MvtPoint(int X, int Y, IReadOnlyDictionary<string, object?> Tags);

/// <summary>A layer of a vector tile with its point features only.</summary>
public sealed record MvtLayer(string Name, int Extent, IReadOnlyList<MvtPoint> Points);

/// <summary>Reads the point features of a decompressed Mapbox Vector Tile 2.x; lines and polygons are skipped.</summary>
public static class Mvt
{
    static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>The most features a tile may hold over all its layers; the 16 z14 tiles over Bologna hold 57,018 Overture house numbers.</summary>
    public const int MaxFeatures = 200_000;

    /// <summary>The layers of <paramref name="tile"/>, tag values typed string, double, long or bool; InvalidDataException when the tile is truncated or malformed, never a partial result.</summary>
    public static IReadOnlyList<MvtLayer> Decode(byte[] tile)
    {
        var left = MaxFeatures;
        return [.. Fields(tile).Where(f => f.Number == 3).Select(f => Layer(f.Bytes, ref left))];
    }

    static MvtLayer Layer(ReadOnlyMemory<byte> m, ref int left)
    {
        string? name = null;
        var extent = 4096;
        List<string> keys = [];
        List<object?> values = [];
        List<ReadOnlyMemory<byte>> features = [];
        foreach (var f in Fields(m))
            switch (f.Number)
            {
                case 1: name = f.Text; break;
                case 2: features.Add(--left >= 0 ? f.Bytes : throw Bad($"more than {MaxFeatures} features")); break; // counted as listed: about 120 bytes each decoded, from 9 in the tile
                case 3: keys.Add(f.Text); break;
                case 4: values.Add(Value(f.Bytes)); break;
                case 5: extent = f.Varint is > 0 and <= int.MaxValue ? (int)f.Varint : throw Bad("an extent out of range"); break;
            }
        if (name is null) throw Bad("a layer without a name");
        List<MvtPoint> points = []; // after the loop: the keys and values may come after the features
        foreach (var f in features)
            if (Point(f, keys, values) is { } p) points.Add(p);
        return new(name, extent, points);
    }

    static MvtPoint? Point(ReadOnlyMemory<byte> m, List<string> keys, List<object?> values)
    {
        List<ulong> tags = [], geometry = [];
        ulong type = 0;
        foreach (var f in Fields(m))
            switch (f.Number)
            {
                case 2: Packed(f.Bytes, tags); break;
                case 3: type = f.Varint; break;
                case 4: Packed(f.Bytes, geometry); break;
            }
        if (type != 1) return null;
        // ponytail: a multipoint gives its first position only; Overture and Protomaps points of interest are single points
        var count = geometry is [var c, ..] && (c & 7) == 1 ? c >> 3 : 0;
        if (count == 0 || (ulong)geometry.Count != 1 + 2 * count) throw Bad("a point whose geometry is not one MoveTo");
        if (tags.Count % 2 != 0) throw Bad("an odd number of tag indexes");
        var d = new Dictionary<string, object?>(tags.Count / 2);
        for (var i = 0; i < tags.Count; i += 2)
        {
            if (tags[i] >= (ulong)keys.Count || tags[i + 1] >= (ulong)values.Count) throw Bad("a tag outside the keys or values");
            d[keys[(int)tags[i]]] = values[(int)tags[i + 1]];
        }
        return new(Zigzag(geometry[1]), Zigzag(geometry[2]), d);
    }

    static object? Value(ReadOnlyMemory<byte> m)
    {
        object? v = null;
        foreach (var f in Fields(m))
            v = f.Number switch
            {
                1 => f.Text,
                2 => f.Wire == 5 ? (double)BinaryPrimitives.ReadSingleLittleEndian(f.Data.Span) : throw Bad("a float that is not 4 bytes"),
                3 => f.Wire == 1 ? BinaryPrimitives.ReadDoubleLittleEndian(f.Data.Span) : throw Bad("a double that is not 8 bytes"),
                4 => (long)f.Varint,
                5 => f.Varint <= long.MaxValue ? (long)f.Varint : throw Bad("an unsigned value beyond the long range"),
                6 => (long)(f.Varint >> 1) ^ -(long)(f.Varint & 1),
                7 => f.Varint != 0,
                _ => v,
            };
        return v;
    }

    // one field of a message: a varint (wire 0) in Raw, or the bytes of a fixed64 (1), length-delimited (2) or fixed32 (5) value in Data
    readonly record struct Field(int Number, int Wire, ulong Raw, ReadOnlyMemory<byte> Data)
    {
        public ulong Varint => Wire == 0 ? Raw : throw Bad($"field {Number} is not a varint");
        public ReadOnlyMemory<byte> Bytes => Wire == 2 ? Data : throw Bad($"field {Number} is not length-delimited");
        public string Text
        {
            get
            {
                try { return Utf8.GetString(Bytes.Span); }
                catch (DecoderFallbackException) { throw Bad("a string that is not UTF-8"); }
            }
        }
    }

    static List<Field> Fields(ReadOnlyMemory<byte> m)
    {
        var b = m.Span;
        List<Field> fields = [];
        for (var i = 0; i < b.Length;)
        {
            var key = Varint(b, ref i);
            if (key >> 3 is 0 or > 536_870_911) throw Bad("a field number outside protobuf's range");
            var (number, wire) = ((int)(key >> 3), (int)(key & 7));
            ulong len;
            switch (wire)
            {
                case 0: fields.Add(new(number, 0, Varint(b, ref i), default)); continue;
                case 1: len = 8; break;
                case 2: len = Varint(b, ref i); break;
                case 5: len = 4; break;
                default: throw Bad($"wire type {wire}");
            }
            if (len > (ulong)(b.Length - i)) throw Bad("a value running past the end");
            fields.Add(new(number, wire, 0, m.Slice(i, (int)len)));
            i += (int)len;
        }
        return fields;
    }

    static void Packed(ReadOnlyMemory<byte> m, List<ulong> into)
    {
        var b = m.Span;
        for (var i = 0; i < b.Length;) into.Add(Varint(b, ref i));
    }

    // protobuf base-128 varint as in PlistTree.Varint, except that one running past the end of its span or over 10 bytes is an error
    static ulong Varint(ReadOnlySpan<byte> b, ref int i)
    {
        ulong v = 0;
        for (var shift = 0; shift < 64 && i < b.Length; shift += 7)
        {
            var x = b[i++];
            v |= (ulong)(x & 0x7F) << shift;
            if (x < 0x80) return v;
        }
        throw Bad("a number running past the end of its field");
    }

    static int Zigzag(ulong v) => v <= uint.MaxValue ? (int)(v >> 1) ^ -(int)(v & 1) : throw Bad("a coordinate beyond 32 bits");

    static InvalidDataException Bad(string what) => new($"Damaged vector tile: {what}.");
}
