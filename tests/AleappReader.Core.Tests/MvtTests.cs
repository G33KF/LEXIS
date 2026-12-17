namespace AleappReader.Core.Tests;

public class MvtTests
{
    [Fact]
    public void Points_and_every_tag_type_round_trip()
    {
        var bar = Tags(("@name", "Bar Città"), ("f", 0.75f), ("d", 44.4938), ("int", -5L), ("uint", 3_000_000_000UL), ("sint", -7), ("open", true));
        var edicola = Tags(("@name", "Edicola"), ("open", false));
        var layer = Mvt.Decode(MvtFixture.Tile(MvtFixture.Layer("place", [(10, 20, bar), (-3, 4100, edicola)]))).Single();
        var (a, b) = (layer.Points[0], layer.Points[1]);
        Assert.Equal(("place", 2), (layer.Name, layer.Points.Count));
        Assert.Equal((10, 20, -3, 4100), (a.X, a.Y, b.X, b.Y));
        Assert.Equal(new Dictionary<string, object?>
        {
            ["@name"] = "Bar Città", ["f"] = 0.75, ["d"] = 44.4938, ["int"] = -5L, ["uint"] = 3_000_000_000L, ["sint"] = -7L, ["open"] = true,
        }, a.Tags);
        Assert.Equal(new Dictionary<string, object?> { ["@name"] = "Edicola", ["open"] = false }, b.Tags);
    }

    [Fact]
    public void Two_layers_decode_in_order_each_with_its_own_tables()
    {
        var layers = Mvt.Decode(MvtFixture.Tile(
            MvtFixture.Layer("address", [(1, 2, Tags(("street", "Via Indipendenza"), ("number", "12")))]),
            MvtFixture.Layer("place", [(3, 4, Tags(("@name", "Forno"), ("confidence", 0.9)))])));
        Assert.Equal(["address", "place"], layers.Select(l => l.Name));
        Assert.Equal("Via Indipendenza", layers[0].Points.Single().Tags["street"]);
        var forno = layers[1].Points.Single();
        Assert.Equal((3, 4), (forno.X, forno.Y));
        Assert.Equal(0.9, forno.Tags["confidence"]);
        Assert.False(forno.Tags.ContainsKey("street"));
    }

    [Fact]
    public void A_line_feature_is_skipped()
    {
        // the fixture's layer, plus a feature of type 2 (LINESTRING 0 0, 1 1): MoveTo(0,0), LineTo(+1,+1)
        byte[] roads = [.. MvtFixture.Layer("roads", [(5, 6, Tags(("kind", "shop")))]), .. Wrap(2, [0x18, 0x02, .. Wrap(4, 0x09, 0x00, 0x00, 0x0A, 0x02, 0x02)])];
        var point = Mvt.Decode(MvtFixture.Tile(roads)).Single().Points.Single();
        Assert.Equal((5, 6), (point.X, point.Y));
        Assert.Equal("shop", point.Tags["kind"]);
    }

    [Fact]
    public void The_extent_is_read_and_is_4096_when_the_layer_gives_none()
    {
        Assert.Equal(512, Mvt.Decode(MvtFixture.Tile(MvtFixture.Layer("pois", [], 512))).Single().Extent);
        var bare = Mvt.Decode(Wrap(3, Wrap(1, (byte)'x'))).Single(); // a layer with only its name
        Assert.Equal(("x", 4096, 0), (bare.Name, bare.Extent, bare.Points.Count));
    }

    [Fact]
    public void A_truncated_tile_is_an_error_not_a_partial_result()
    {
        var tile = MvtFixture.Tile(MvtFixture.Layer("place", [(10, 20, Tags(("@name", "Bar"), ("confidence", 0.8))), (30, 40, Tags(("@name", "Forno")))]));
        Assert.Equal(2, Mvt.Decode(tile).Single().Points.Count);
        for (var n = 1; n < tile.Length; n++)
            Assert.Throws<InvalidDataException>(() => Mvt.Decode(tile[..n]));
    }

    [Fact]
    public void A_varint_running_past_the_end_of_its_field_is_an_error()
    {
        // the geometry's last byte promises more: read past its field, it would end on the layer's extent field and look valid
        byte[] layer = [.. Wrap(1, (byte)'p'), .. Wrap(2, [0x18, 0x01, .. Wrap(4, 0x09, 0x02, 0x82)]), 0x28, 0x01];
        Assert.Throws<InvalidDataException>(() => Mvt.Decode(Wrap(3, layer)));
        Assert.Throws<InvalidDataException>(() => Mvt.Decode([.. Enumerable.Repeat((byte)0x80, 10), 0x01])); // 11 bytes: longer than any 64-bit varint
    }

    [Fact]
    public void A_tag_pointing_outside_the_keys_or_values_is_an_error()
    {
        byte[] feature = [.. Wrap(2, 0x00, 0x00), 0x18, 0x01, .. Wrap(4, 0x09, 0x00, 0x00)]; // tag (key 0, value 0) in a layer with no tables
        Assert.Throws<InvalidDataException>(() => Mvt.Decode(Wrap(3, [.. Wrap(1, (byte)'p'), .. Wrap(2, feature)])));
    }

    [Fact]
    public void A_tile_of_more_features_than_the_cap_is_an_error_whatever_its_layers()
    {
        var bare = (0, 0, (IReadOnlyDictionary<string, object>)new Dictionary<string, object>());
        byte[] Layer(string name, int n) => MvtFixture.Layer(name, [.. Enumerable.Repeat(bare, n)]);
        Assert.Equal(Mvt.MaxFeatures, Mvt.Decode(MvtFixture.Tile(Layer("a", Mvt.MaxFeatures))).Single().Points.Count);
        Assert.Throws<InvalidDataException>(() => Mvt.Decode(MvtFixture.Tile(Layer("a", Mvt.MaxFeatures / 2), Layer("b", Mvt.MaxFeatures / 2 + 1))));
    }

    static IReadOnlyDictionary<string, object> Tags(params (string Key, object Value)[] tags) => tags.ToDictionary(t => t.Key, t => t.Value);

    // a length-delimited field written by hand, for shapes the fixture does not make (body under 128 bytes)
    static byte[] Wrap(int field, params byte[] body) => [(byte)(field << 3 | 2), (byte)body.Length, .. body];
}
