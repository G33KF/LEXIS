using System.IO;
using AleappReader.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AleappReader.Core.Tests;

public class SqliteQueryLibraryTests
{
    static SavedQuery Health() => SqliteQueryLibrary.Load(null, out _).Single(q => q.Name.StartsWith("Apple Health"));

    [Fact]
    public void Every_embedded_query_is_complete_and_has_no_semicolon_the_reader_would_refuse()
    {
        var all = SqliteQueryLibrary.Load(null, out var problem);
        Assert.Equal("", problem);
        Assert.NotEmpty(all);
        Assert.All(all, q => { Assert.NotEmpty(q.Tables); Assert.DoesNotContain(';', q.Sql); });
    }

    [Fact]
    public void A_query_is_offered_only_when_every_table_it_names_exists()
    {
        var all = SqliteQueryLibrary.Load(null, out _);
        Assert.Empty(SqliteQueryLibrary.For(all, ["samples", "objects"]));
        Assert.Contains(SqliteQueryLibrary.For(all, [.. Health().Tables.Select(t => t.ToUpperInvariant()), "other"]), q => q.Name == Health().Name);
    }

    [Fact]
    public void The_examiners_file_adds_queries_and_an_incomplete_entry_is_named_not_loaded()
    {
        var f = Path.GetTempFileName();
        try
        {
            File.WriteAllText(f, """[{"name":"Mine","tables":["t"],"sql":"SELECT 1"},{"name":"Broken","tables":[]}]""");
            var all = SqliteQueryLibrary.Load(f, out var problem);
            Assert.Contains(all, q => q.Name == "Mine" && q.Sql == "SELECT 1");
            Assert.DoesNotContain(all, q => q.Name == "Broken");
            Assert.Contains("Broken", problem);
        }
        finally { File.Delete(f); }
    }

    [Fact]
    public void The_health_query_runs_through_the_read_only_guard_with_utc_times_names_and_provenance_through_objects()
    {
        var db = Path.Combine(Path.GetTempPath(), $"hk-{Guid.NewGuid():N}.sqlite");
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            // made-up rows with the columns the query reads from healthdb_secure.sqlite
            cmd.CommandText = """
                CREATE TABLE samples (data_id INTEGER PRIMARY KEY, start_date REAL, end_date REAL, data_type INTEGER);
                CREATE TABLE quantity_samples (data_id INTEGER PRIMARY KEY, quantity REAL, original_quantity REAL, original_unit INTEGER);
                CREATE TABLE unit_strings (ROWID INTEGER PRIMARY KEY, unit_string TEXT);
                CREATE TABLE category_samples (data_id INTEGER PRIMARY KEY, value INTEGER);
                CREATE TABLE objects (data_id INTEGER PRIMARY KEY, provenance INTEGER, type INTEGER, creation_date REAL);
                CREATE TABLE data_provenances (ROWID INTEGER PRIMARY KEY, origin_product_type TEXT, source_version TEXT, tz_name TEXT);
                CREATE TABLE metadata_keys (ROWID INTEGER PRIMARY KEY, key TEXT);
                CREATE TABLE metadata_values (object_id INTEGER, key_id INTEGER, string_value TEXT, numerical_value REAL);
                INSERT INTO samples VALUES (1, 0, 60, 187), (2, 120, 180, 9999);
                INSERT INTO quantity_samples VALUES (1, 1.25, 4.5, 1);
                INSERT INTO unit_strings VALUES (1, 'km/hr');
                INSERT INTO objects VALUES (1, 7, 1, 30), (2, 7, 1, 150);
                INSERT INTO data_provenances VALUES (7, 'Watch6,1', '10.1', 'Europe/Rome');
                INSERT INTO metadata_keys VALUES (1, 'HKAlgorithmVersion'), (2, 'HKMetadataKeyDevicePlacementSide');
                INSERT INTO metadata_values VALUES (1, 1, NULL, 2), (1, 2, 'left', NULL);
                """;
            cmd.ExecuteNonQuery();
        }
        try
        {
            using var f = SqliteFile.Open(db);
            var r = f.Run(Health().Sql, applyWal: false);
            object? V(int row, string col) => r.Rows[row][r.Columns.ToList().IndexOf(col)];
            Assert.Equal(2, r.Rows.Count);
            Assert.Equal("2001-01-01 00:02:00", V(0, "Start (UTC)"));
            Assert.Equal("9999", V(0, "Data Type (as stored)")!.ToString());
            Assert.Null(V(0, "Data Type Name"));
            Assert.Equal("Walking Speed", V(1, "Data Type Name"));
            Assert.Equal("examiner query", V(1, "Type Name Source"));
            Assert.Equal("km/hr", V(1, "Original Unit"));
            Assert.Equal("Watch6,1", V(1, "Origin Product"));
            Assert.Equal("Europe/Rome", V(1, "Time Zone"));
            Assert.Equal("HKAlgorithmVersion=2.0 | HKMetadataKeyDevicePlacementSide=left", V(1, "Metadata"));
        }
        finally { File.Delete(db); }
    }
}
