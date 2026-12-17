using System.IO;
using System.Windows.Media;
using AleappReader.Core;

namespace AleappReader.App.ViewModels;

/// <summary>An account as a row of the accounts table: the card (<see cref="AccountsOverview"/>), its picture when the
/// extraction or the report's copy has it, and its main values one per column.</summary>
public sealed record AccountCardView(AccountCard Card, ImageSource? Picture)
{
    const long MaxPicture = 5_000_000;

    string Of(params string[] labels) =>
        string.Join(", ", Card.Values.Where(v => labels.Contains(v.Label)).Select(v => v.Value).Distinct(StringComparer.OrdinalIgnoreCase));

    public string Name => Of("Full name") is { Length: > 0 } n ? n : Of("Nickname");
    public string Username => Of("Username");
    public string Phone => Of("Phone");
    public string Email => Of("E-mail");
    public string Ids => Of("UID", "DSID", "Account ID", "Account");
    public string Services => Of("Service");

    /// <summary>Shows every value of the account in the details, each with where it was read from, then its artifacts.</summary>
    public void Show(DetailsViewModel details) =>
        details.ShowFields(Card.Title, Core.Loc.T("Account · {0} values from {1} artifacts", Card.Values.Count, Card.Sources.Split(", ").Length),
            [.. Card.Values.Select(v => KeyValuePair.Create(v.Caption, $"{v.Value}\n{v.Hint}")), KeyValuePair.Create(Core.Loc.T("Artifacts"), Card.Sources.Replace(", ", "\n"))]);

    /// <summary>The accounts of a device, read off the UI thread; each picture only from a file of the extraction, or from
    /// the copy the LEAPP kept of it under data/ (part of the processing, there with the extraction detached), never
    /// fetched online.</summary>
    public static Task<IReadOnlyList<AccountCardView>> LoadAsync(CaseSession s) => Task.Run<IReadOnlyList<AccountCardView>>(() =>
    {
        using var con = s.OpenDb();
        var files = s.Extraction;
        // each picture fails alone: a crafted path or picture leaves its account without one, never the table empty;
        // decoded at thumbnail size, so a picture that declares a huge size is not decoded in full
        ImageSource? PictureOf(string p)
        {
            try
            {
                var b = files is not null && files.Contains(p) ? files.Read(p, MaxPicture)
                    : s.ResolveInCase(Path.Combine("data", p.TrimStart('/'))) is { } copy && new FileInfo(copy) is { Exists: true, Length: <= MaxPicture }
                    ? File.ReadAllBytes(copy) : null;
                return b is null ? null : GalleryViewModel.Thumb(new MemoryStream(b), 96);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
                                          or InvalidDataException) { return null; }
        }
        return AccountsOverview.Build(con, s.Manifest.Artifacts.Where(a => a.RecordCount > 0))
            .Select(c => new AccountCardView(c, c.Pictures.Select(PictureOf).FirstOrDefault(i => i is not null)))
            .ToList();
    });
}
