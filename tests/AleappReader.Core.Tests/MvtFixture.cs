using System.Buffers.Binary;
using System.Text;

namespace AleappReader.Core.Tests;

/// <summary>Encodes Mapbox Vector Tiles of point features, tag values typed string, float, double, long (int), ulong (uint), int (sint) and bool.</summary>
public static class MvtFixture
{
    /// <summary>One layer message with point features, its keys and values shared between features as real tiles have them.</summary>
    public static byte[] Layer(string name, IReadOnlyList<(int X, int Y, IReadOnlyDictionary<string, object> Tags)> points, int extent = 4096)
    {
        List<string> keys = [];
        List<object> values = [];
        List<byte> layer = [];
        Bytes(layer, 1, Encoding.UTF8.GetBytes(name));
        foreach (var (x, y, tags) in points)
        {
            List<byte> t = [], g = [], f = [];
            foreach (var (k, v) in tags)
            {
                Varint(t, (ulong)Index(keys, k));
                Varint(t, (ulong)Index(values, v));
            }
            foreach (var c in new[] { 9UL, Zigzag(x), Zigzag(y) }) Varint(g, c); // one MoveTo, one point
            Bytes(f, 2, [.. t]);
            Key(f, 3, 0);
            Varint(f, 1); // POINT
            Bytes(f, 4, [.. g]);
            Bytes(layer, 2, [.. f]);
        }
        foreach (var k in keys) Bytes(layer, 3, Encoding.UTF8.GetBytes(k)); // the tables after the features: the reader must not care
        foreach (var v in values) Bytes(layer, 4, Value(v));
        Key(layer, 5, 0);
        Varint(layer, (ulong)extent);
        Key(layer, 15, 0);
        Varint(layer, 2); // version, a field the reader skips
        return [.. layer];
    }

    /// <summary>A tile of the given layer messages, each one as field 3.</summary>
    public static byte[] Tile(params byte[][] layers)
    {
        List<byte> tile = [];
        foreach (var l in layers) Bytes(tile, 3, l);
        return [.. tile];
    }

    static byte[] Value(object v)
    {
        List<byte> b = [];
        var le = new byte[8];
        switch (v)
        {
            case string s: Bytes(b, 1, Encoding.UTF8.GetBytes(s)); break;
            case float f: Key(b, 2, 5); BinaryPrimitives.WriteSingleLittleEndian(le, f); b.AddRange(le[..4]); break;
            case double d: Key(b, 3, 1); BinaryPrimitives.WriteDoubleLittleEndian(le, d); b.AddRange(le); break;
            case long l: Key(b, 4, 0); Varint(b, (ulong)l); break;
            case ulong u: Key(b, 5, 0); Varint(b, u); break;
            case int i: Key(b, 6, 0); Varint(b, (ulong)((long)i << 1 ^ (long)i >> 63)); break;
            case bool x: Key(b, 7, 0); Varint(b, x ? 1UL : 0UL); break;
            default: throw new ArgumentException($"No vector tile value type for {v.GetType().Name}.");
        }
        return [.. b];
    }

    static int Index<T>(List<T> table, T item)
    {
        var i = table.IndexOf(item);
        if (i < 0) { table.Add(item); i = table.Count - 1; }
        return i;
    }

    static ulong Zigzag(int v) => (uint)(v << 1 ^ v >> 31);
    static void Key(List<byte> b, int field, int wire) => Varint(b, (ulong)(field << 3 | wire));
    static void Bytes(List<byte> b, int field, byte[] value) { Key(b, field, 2); Varint(b, (ulong)value.Length); b.AddRange(value); }

    static void Varint(List<byte> b, ulong v)
    {
        for (; v >= 0x80; v >>= 7) b.Add((byte)(v | 0x80));
        b.Add((byte)v);
    }
}
