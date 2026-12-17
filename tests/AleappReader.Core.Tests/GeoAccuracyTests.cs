namespace AleappReader.Core.Tests;

/// <summary>The accuracy the map's filter reads from a record: metres unless the header names another unit.</summary>
public class GeoAccuracyTests
{
    [Theory]
    [InlineData(12.5, "Horizontal Accuracy", 12.5)]
    [InlineData(3L, "Accuracy (m)", 3.0)]
    [InlineData("0.2", "Accuracy (km)", 200.0)]
    [InlineData(2.0, "accuracy_kilometres", 2000.0)]
    [InlineData(10L, "Uncertainty (ft)", 3.048)]
    [InlineData(1.0, "Accuracy miles", 1609.344)]
    [InlineData(0.0, "Accuracy", 0.0)]
    public void Accuracy_is_read_in_metres(object value, string header, double metres) =>
        Assert.Equal(metres, GeoExtractor.Metres(value, header)!.Value, 6);

    [Theory]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData("NaN")]
    [InlineData("about 10 m")]
    [InlineData(null)]
    public void A_value_that_is_not_a_distance_states_no_accuracy(object? value) =>
        Assert.Null(GeoExtractor.Metres(value, "Horizontal Accuracy"));
}
