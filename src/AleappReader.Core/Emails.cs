using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>One email of a mail table (<see cref="ArtifactInfo.Email"/>), as stored: the record keeps every other field.</summary>
public sealed record EmailItem(ArtifactInfo Artifact, long RowId, string Time, string From, string To, string Cc, string Subject,
    string Preview, string Folder, string Account, string Attachments, string Read)
{
    public bool HasAttachments => Attachments is not ("" or "0" or "No" or "False" or "false");
    /// <summary>What a filter reads: every shown field, and the body behind the preview.</summary>
    public IReadOnlyCollection<string?> Cells { get; init; } = [];
    /// <summary>The instant of Time (Unix seconds) when the record stores it as a timestamp; null for a date written as text.</summary>
    public long? Epoch { get; init; }
}

public static class Emails
{
    /// <summary>The emails of mail tables, newest first; per table the newest <paramref name="max"/> (Truncated names the
    /// tables cut).</summary>
    public static (List<EmailItem> Items, List<ArtifactInfo> Truncated) Load(SqliteConnection con, IEnumerable<ArtifactInfo> arts, int max)
    {
        var items = new List<EmailItem>();
        var cut = new List<ArtifactInfo>();
        Dictionary<string, string>? names = null;   // read once, for a table with no account column (Task 154)
        foreach (var a in arts)
        {
            if (a.Email is not { } v) continue;
            var page = ArtifactQuery.Query(con, a, new PageRequest(Limit: max, SortColumn: v.Time, Descending: true));
            if (page.Total > max) cut.Add(a);
            var at = page.Columns.Select((c, i) => (c.Sql, i)).ToDictionary(x => x.Sql, x => x.i);
            foreach (var row in page.Rows)
            {
                string Get(string? sql) => sql is not null && at.TryGetValue(sql, out var i) ? ValueFormatter.Display(row.Values[i], page.Columns[i]) : "";
                string Named(string? addr, string? name) => (Get(addr), Get(name)) switch
                {
                    ("", var n) => n,
                    (var x, "") => x,
                    (var x, var n) => x.Contains(n, StringComparison.OrdinalIgnoreCase) ? x : $"{n} <{x}>",
                };
                string Account() => v.Account is not null ? Get(v.Account)
                    : v.Folder is null ? "" : MailAccounts.Of(Get(v.Folder), names ??= MailAccounts.Names(con));
                var body = Get(v.Body);
                var preview = Get(v.Preview) is { Length: > 0 } p ? p : body;
                preview = string.Join(' ', preview.Split((char[]?)null, 60, StringSplitOptions.RemoveEmptyEntries));
                var item = new EmailItem(a, row.RowId, Get(v.Time), Named(v.From, v.FromName), Named(v.To, v.ToName), Get(v.Cc), Get(v.Subject),
                    preview.Length > 200 ? preview[..200] + "…" : preview, Get(v.Folder), Account(), Get(v.Attachments), Get(v.Read));
                long? epoch = v.Time is not null && at.TryGetValue(v.Time, out var ti) && page.Columns[ti].IsDateTime
                    && ValueFormatter.TryEpoch(row.Values[ti], out var t) ? t.ToUnixTimeSeconds() : null;
                items.Add(item with { Cells = [item.From, item.To, item.Cc, item.Subject, item.Folder, item.Account, item.Attachments, body, Get(v.Bcc)], Epoch = epoch });
            }
        }
        // by instant, not by the shown text (local time, its offset changing with DST; a text date as written); undated text after
        items.Sort((x, y) => x.Epoch is { } p ? (y.Epoch is { } q ? q.CompareTo(p) : -1) : y.Epoch is null ? string.CompareOrdinal(y.Time, x.Time) : 1);
        return (items, cut);
    }
}
