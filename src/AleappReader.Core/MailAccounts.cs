using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>The account of an email whose table has no account column (Task 154): Apple Mail names it in the mailbox,
/// imap://&lt;account identifier&gt;/INBOX, and the device's accounts (iOS Accounts3, as iLEAPP reports it: identifier,
/// username) give its address.</summary>
public static class MailAccounts
{
    /// <summary>The account part of a folder written as a URL (scheme://account/folder); "" for any other folder.</summary>
    public static string IdOf(string folder)
    {
        var i = folder.IndexOf("://", StringComparison.Ordinal);
        if (i <= 0) return "";
        var rest = folder[(i + 3)..];
        var end = rest.IndexOf('/');
        return Uri.UnescapeDataString(end < 0 ? rest : rest[..end]);
    }

    /// <summary>The account a folder names, as its address when the device lists it, else its identifier; "" for none.</summary>
    public static string Of(string folder, IReadOnlyDictionary<string, string> names) =>
        IdOf(folder) is { Length: > 0 } id ? names.GetValueOrDefault(id, id) : "";

    /// <summary>The device's accounts by identifier: every table of the report with an identifier and a username column
    /// ("address (description)" when it has an account_desc); empty when there is none.</summary>
    public static Dictionary<string, string> Names(SqliteConnection con)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "SELECT m.name, EXISTS(SELECT 1 FROM pragma_table_info(m.name) WHERE name = 'account_desc') FROM sqlite_master m " +
                              "WHERE m.type = 'table' AND EXISTS(SELECT 1 FROM pragma_table_info(m.name) WHERE name = 'identifier') " +
                              "AND EXISTS(SELECT 1 FROM pragma_table_info(m.name) WHERE name = 'username')";
            var tables = new List<(string Name, bool Desc)>();
            using (var r = cmd.ExecuteReader())
                while (r.Read()) tables.Add((r.GetString(0), r.GetInt64(1) == 1));
            foreach (var (t, desc) in tables)
            {
                cmd.CommandText = $"SELECT identifier, username{(desc ? ", account_desc" : ", NULL")} FROM \"{t.Replace("\"", "\"\"")}\" " +
                                  "WHERE identifier IS NOT NULL AND username IS NOT NULL AND username <> ''";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    names.TryAdd(Convert.ToString(r.GetValue(0))!, r.GetValue(1) + (r.IsDBNull(2) || $"{r.GetValue(2)}" == "" ? "" : $" ({r.GetValue(2)})"));
            }
        }
        catch (SqliteException) { }   // no account names: the identifiers are shown
        return names;
    }
}
