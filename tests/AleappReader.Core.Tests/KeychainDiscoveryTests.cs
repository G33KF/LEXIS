using System.IO.Compression;

namespace AleappReader.Core.Tests;

public class KeychainDiscoveryTests
{
    const string Udid = "00008110-001A2B3C4D5E6F70";

    [Fact]
    public void A_keychain_beside_the_extraction_is_found_preferring_the_one_naming_the_device()
    {
        var root = Directory.CreateTempSubdirectory("kc").FullName;
        try
        {
            var fs = Directory.CreateDirectory(Path.Combine(root, Udid, "fs")).FullName;
            var zip = Path.Combine(fs, "full.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                z.CreateEntry("extra/KeychainDump/backup_keychain_v2.plist");
            Assert.Null(ExtractionRunner.KeychainBeside(zip));
            Assert.Equal("extra/KeychainDump/backup_keychain_v2.plist", ExtractionRunner.KeychainInside(zip));

            var other = Path.Combine(root, "AAAAAAAA-BBBBBBBBBBBBBBBB_keychain.plist");
            File.WriteAllText(other, "");
            Assert.Equal(other, ExtractionRunner.KeychainBeside(zip)); // the only one
            var mine = Path.Combine(root, Udid, Udid + "_keychain.plist");
            File.WriteAllText(mine, "");
            Assert.Equal(mine, ExtractionRunner.KeychainBeside(zip)); // the device's, among two
            File.Delete(mine);
            File.WriteAllText(Path.Combine(root, "x_keychain.plist"), "");
            Assert.Null(ExtractionRunner.KeychainBeside(zip)); // two, neither the device's: not guessed
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void An_android_keystore_export_beside_the_extraction_is_found_and_a_keychain_is_not_taken_for_one()
    {
        var root = Directory.CreateTempSubdirectory("ks").FullName;
        try
        {
            var zip = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "fs")).FullName, "full.zip");
            File.WriteAllText(zip, "");
            File.WriteAllText(Path.Combine(root, "x_keychain.plist"), "");
            Assert.Null(ExtractionRunner.KeychainBeside(zip, ExtractionRunner.KeystorePatterns));
            var keystore = Path.Combine(root, "SERIAL_android_keystore.zip");
            File.WriteAllText(keystore, "");
            Assert.Equal(keystore, ExtractionRunner.KeychainBeside(zip, ExtractionRunner.KeystorePatterns));
            Assert.Equal(Path.Combine(root, "x_keychain.plist"), ExtractionRunner.KeychainBeside(zip));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_keychain_lines_of_the_ileapp_log_are_read_back()
    {
        var root = Directory.CreateTempSubdirectory("kc").FullName;
        try
        {
            Assert.Null(ExtractionRunner.KeychainLog(root));
            var logs = Directory.CreateDirectory(Path.Combine(root, "_HTML", "_Script_Logs")).FullName;
            File.WriteAllText(Path.Combine(logs, "Screen_Output.html"),
                "Processing started<br>\nKeychain: read 3 entries from C:\\k &amp; c.plist<br>\nFind My safe locations: no BeaconStore key in a keychain, records not decrypted<br>\n" +
                "Find My items: no FMIPDataManager key in a keychain, Items.data not decrypted<br>\n");
            Assert.Equal(["Keychain: read 3 entries from C:\\k & c.plist", "Find My safe locations: no BeaconStore key in a keychain, records not decrypted",
                          "Find My items: no FMIPDataManager key in a keychain, Items.data not decrypted"],
                ExtractionRunner.KeychainLog(root));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_error_of_each_failed_artifact_is_read_back_from_the_log()
    {
        var root = Directory.CreateTempSubdirectory("fail").FullName;
        try
        {
            Assert.Null(ExtractionRunner.FailureReasons(root));
            var logs = Directory.CreateDirectory(Path.Combine(root, "_HTML", "_Script_Logs")).FullName;
            File.WriteAllText(Path.Combine(logs, "Screen_Output.html"),
                "[1/3] Ok [ok] artifact started at 10:00:00 UTC<br>\nError was logged by the artifact itself<br>\nOk [ok] artifact completed in 0.1s<br>\n" +
                "[2/3] calendarList [calendarAll] artifact started at 10:00:01 UTC<br>\nReading calendarList artifact had errors!<br>\nError was its own first line<br>\n" +
                "Error was file is not a database &amp; more<br>\nException Traceback: Traceback (most recent call last):<br>\ncalendarList [calendarAll] artifact failed after 0.0s<br>\n" +
                "[3/3] Silent [quiet] artifact started at 10:00:02 UTC<br>\nSilent [quiet] artifact failed after 0.2s<br>\n");
            var reasons = ExtractionRunner.FailureReasons(root)!;
            Assert.Equal(["calendarList", "Silent"], reasons.Keys);
            Assert.Equal(("file is not a database & more", ""), (reasons["calendarList"], reasons["Silent"]));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_LEXIS_extensions_not_applied_are_read_back_from_the_log()
    {
        var root = Directory.CreateTempSubdirectory("lexis").FullName;
        try
        {
            Assert.Null(ExtractionRunner.LexisNotApplied(root));
            var logs = Directory.CreateDirectory(Path.Combine(root, "_HTML", "_Script_Logs")).FullName;
            File.WriteAllText(Path.Combine(logs, "Screen_Output.html"),
                "Info: 1200 modules loaded.<br>\nLEXIS extension weChat not applied: ValueError: hunk at line 40 no longer matches the public file; the public module is used<br>\n" +
                "[1/2] Chats [LEXIS_Carved] artifact started at 10:00:00 UTC<br>\nLEXIS extension LEXIS_Carved not applied to 'chats': KeyError: 'x'; the public artifact ran instead<br>\n");
            Assert.Equal(["weChat", "LEXIS_Carved (chats)"], ExtractionRunner.LexisNotApplied(root)!);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_keychain_iLEAPP_read_without_logging_it_is_named_by_its_artifacts()
    {
        static ArtifactInfo A(string category, string? source, long records) =>
            new() { Category = category, Name = category + source + records, TableName = "t", SourcePath = source, RecordCount = records, Columns = [] };
        var kc = @"extra\KeychainDump\backup_keychain_v2.plist";
        Assert.Equal([(kc, 1267L)], ExtractionRunner.KeychainRead(
            [A("Keychain", kc, 1258), A("Keychain", kc.ToUpperInvariant(), 9), A("Keychain", kc, 0), A("Keychain", null, 5), A("Accounts", "x.plist", 3)]));
        Assert.Empty(ExtractionRunner.KeychainRead([A("Accounts", kc, 3)]));
    }

    [Fact]
    public void Keys_only_LEXIS_copies_declare_keep_their_app_under_the_generic_upstream_category()
    {
        Assert.Equal("Keychain", LegacyCategories.Of("ileapp", "keychain_generic", "LEXIS_Keychain", "Keychain Passwords", "Accounts & Credentials"));
        Assert.Equal("AllTrails", LegacyCategories.Of("aleapp", "alltrails_reviews", "LEXIS_AllTrails", "Reviews", "Health & Fitness"));
        Assert.Equal("WeChat", LegacyCategories.Of("aleapp", "wechat_calls", "weChat", "Calls", "Messaging"));
        // upstream modules named without "App - ": by module, else Paytm and PhonePe share one generic category and are no app
        Assert.Equal("Paytm", LegacyCategories.Of("aleapp", "get_paytm_passbook", "paytm", "Paytm Passbook", "Finance & Payments"));
        Assert.Equal("PhonePe", LegacyCategories.Of("aleapp", "get_phonepe_transactions", "phonepe", "PhonePe Transactions", "Finance & Payments"));
        // Session's messages stay with its account and attachments (sessionMessenger), as the LEXIS module filed them
        Assert.Equal("Session Messenger", LegacyCategories.Of("aleapp", "get_sessionmessages", "sessionMessages", "Session - Messages", "Messaging"));
    }
}
