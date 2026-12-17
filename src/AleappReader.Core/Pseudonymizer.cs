using System.Text;
using System.Text.RegularExpressions;

namespace AleappReader.Core;

/// <summary>
/// Reversible pseudonymization of what goes to an AI model (from KFRAMEWORK KAI_Pseudonymize, adapted): e-mail addresses,
/// IBANs, phone numbers, the case's identifiers and people's names become placeholders (EMAIL_3, PHONE_7, ID_2, PERSON_12)
/// before a request leaves, and the answer gets the values back before it is kept. Placeholders are kept in the case's AI
/// base (<see cref="AiStore.MaskOf"/>): the same value has the same placeholder in every request and in the MCP server the
/// Claude CLI starts. Record keys ([table#row], [media#id]) are never touched, so citations still resolve. Images, audio and
/// video frames are sent as they are: only text is pseudonymized.
/// </summary>
public sealed partial class Pseudonymizer
{
    public const string Instruction = " Words like PERSON_3, PHONE_2, EMAIL_1, IBAN_1 or ID_4 stand for names, numbers and addresses hidden " +
                                      "before sending: keep each exactly as written, never guess what it hides.";
    const int MinName = 3, MinId = 4, MinDigitId = 6, PhoneTail = 9;

    readonly AiStore _store;
    readonly Regex? _names, _ids;
    readonly HashSet<string> _phones; // last nine digits of the case's known numbers: which runs of digits are numbers
    readonly List<string> _intl;      // the known numbers with their country code, as CrossDevice.PhoneKey keys them
    readonly Dictionary<string, string> _numbers = new(StringComparer.Ordinal); // national key → the number it stands for
    readonly Dictionary<string, string> _fwd = new(StringComparer.Ordinal), _back = new(StringComparer.Ordinal);
    readonly Lock _lock = new();

    public Pseudonymizer(AiStore store, IEnumerable<string> names, IEnumerable<string> ids, IEnumerable<string> phones)
    {
        _store = store;
        _names = Alternation(names.Select(n => n.Trim()).Where(n => n.Length >= MinName && n.Any(char.IsLetter)));
        // an identifier has a digit or a separator (a word alone is a name, or a word); digits alone need six
        _ids = Alternation(ids.Select(i => i.Trim()).Where(i => i.Length >= MinId && (i.All(char.IsAsciiDigit) ? i.Length >= MinDigitId
            : i.Any(char.IsAsciiDigit) || i.Any(ch => ch is '@' or '.' or '_' or '-' or ':'))));
        var known = phones.ToList();
        _phones = [.. known.Select(Tail).OfType<string>()];
        _intl = [.. known.Select(p => CrossDevice.PhoneKey(p, true)).OfType<string>().Where(k => k.StartsWith("tel:+", StringComparison.Ordinal)).Distinct()];
    }

    // the placeholder's key: two numbers of different countries are two placeholders; one without its country code is the
    // known international number it ends with when only one does (CrossDevice.PhoneAliases), else itself
    string NumberOf(string value)
    {
        var k = CrossDevice.PhoneKey(value, true) ?? "tel:" + new string(value.Where(char.IsAsciiDigit).ToArray());
        if (k.StartsWith("tel:+", StringComparison.Ordinal)) return k;
        if (!_numbers.TryGetValue(k, out var n)) _numbers[k] = n = CrossDevice.PhoneAliases(_intl.Append(k)).GetValueOrDefault(k, k);
        return n;
    }

    /// <summary>Whole words only, longest first: a short name never rewrites the inside of another word or name.</summary>
    static Regex? Alternation(IEnumerable<string> values)
    {
        var list = values.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(v => v.Length).ThenBy(v => v, StringComparer.Ordinal).ToList();
        return list.Count == 0 ? null
            : new Regex(@"(?<![\p{L}\p{N}_@.])(?:" + string.Join("|", list.Select(Regex.Escape)) + @")(?![\p{L}\p{N}_]|\.[\p{L}\p{N}])",
                        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    static string? Tail(string phone)
    {
        var d = new string(phone.Where(char.IsAsciiDigit).ToArray());
        return d.Length >= PhoneTail ? d[^PhoneTail..] : null;
    }

    /// <summary>The text with every value it holds replaced by its placeholder.</summary>
    public string Mask(string text)
    {
        if (text == "") return text;
        lock (_lock)
        {
            text = Outside(text, Email(), m => Placeholder("EMAIL", m.Value.ToLowerInvariant(), m.Value));
            text = Outside(text, Iban(), m => Placeholder("IBAN", m.Value.Replace(" ", "").ToUpperInvariant(), m.Value));
            // an international number always; another run of digits only when the case knows it as a number
            text = Outside(text, Phone(), m => Tail(m.Value) is { } t && (m.Value.StartsWith('+') || m.Value.StartsWith("00") || _phones.Contains(t))
                ? Placeholder("PHONE", NumberOf(m.Value), m.Value) : m.Value);
            if (_ids is not null) text = Outside(text, _ids, m => Placeholder("ID", m.Value.ToLowerInvariant(), m.Value));
            if (_names is not null) text = Outside(text, _names, m => Placeholder("PERSON", m.Value.ToLowerInvariant(), m.Value));
            return text;
        }
    }

    /// <summary>The text with the values back. A placeholder the base does not hold (one the model made up) stays as written.</summary>
    public string Restore(string text)
    {
        lock (_lock)
            return Placeholders().Replace(text, m =>
            {
                if (_back.TryGetValue(m.Value, out var v)) return v;
                if (!long.TryParse(m.Groups[2].Value, out var n) || _store.Unmask(m.Groups[1].Value, n) is not { } known) return m.Value;
                return _back[m.Value] = known; // given by the MCP server, in its own process
            });
    }

    string Placeholder(string cls, string key, string value)
    {
        var k = cls + "|" + key;
        if (_fwd.TryGetValue(k, out var ph)) return ph;
        ph = _store.MaskOf(cls, key, value);
        _back.TryAdd(ph, value);
        return _fwd[k] = ph;
    }

    /// <summary>Replaces matches only outside record keys and placeholders already given.</summary>
    static string Outside(string text, Regex rx, MatchEvaluator f)
    {
        var sb = new StringBuilder(text.Length);
        int last = 0;
        foreach (Match m in Protected().Matches(text))
        {
            sb.Append(rx.Replace(text[last..m.Index], f)).Append(m.Value);
            last = m.Index + m.Length;
        }
        return sb.Append(rx.Replace(text[last..], f)).ToString();
    }

    /// <summary>The names and identifiers of a case's people: the contact and account artifacts (name and identifier
    /// columns) and the chats (sender and chat name). ponytail: read once per case; a case opened again reads them again.</summary>
    public static Pseudonymizer For(CaseSession s, AiStore store) => For([s], store);

    /// <summary>The people of several devices, for a request about all of them kept in <paramref name="store"/> (a COE of the case:
    /// a contact known only to the second device is masked too). Cached per base and devices.</summary>
    public static Pseudonymizer For(IReadOnlyList<CaseSession> sessions, AiStore store)
    {
        lock (Cache)
        {
            var key = sessions.Count == 1 ? store.Path : store.Path + "|" + string.Join("|", sessions.Select(x => x.RootDir));
            if (Cache.TryGetValue(key, out var known)) return known;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var phones = new HashSet<string>(StringComparer.Ordinal);
            // fail-closed: a people table that is there and cannot be read leaves names unmasked, so nothing is sent and
            // nothing is cached (the next request tries again)
            var unread = new List<string>();
            foreach (var s in sessions) Read(s, names, ids, phones, unread);
            if (unread.Count > 0)
                throw new AiException("Pseudonymization could not read " + string.Join("; ", unread) + ". Nothing was sent: names there would go unmasked.");
            // a category's or an app's own name is not a person: an Android account named after its app (Threema, WhatsApp)
            // would otherwise hide the app wherever it is written, artifact and category names included
            foreach (var a in sessions.SelectMany(x => x.Manifest.Artifacts))
            {
                names.Remove(a.Category);
                names.Remove(a.Name.Split(" - ")[0].Trim());
            }
            return Cache[key] = new Pseudonymizer(store, names, ids, phones);
        }
    }

    static void Read(CaseSession s, HashSet<string> names, HashSet<string> ids, HashSet<string> phones, List<string> unread)
    {
        using var con = s.OpenDb();
        // RecordCount 0 is also what a manifest without record_count gives: those tables are read too
        foreach (var a in s.Manifest.Artifacts.Where(a => a.RecordCount <= MaxRows))
        {
            var people = a.Conversation is null && (PeopleArtifact().IsMatch(a.Name) || a.Category.Contains("contact", StringComparison.OrdinalIgnoreCase));
            try
            {
                foreach (var c in ArtifactQuery.ExistingColumns(con, a))
                {
                    if (Kind(c, a, people) is not (var kind and not 0)) continue;
                    using var cmd = con.CreateCommand();
                    cmd.CommandText = $"SELECT DISTINCT TRIM(CAST({ArtifactQuery.Q(c.Sql)} AS TEXT)) FROM {ArtifactQuery.Q(a.TableName)} " +
                                      $"WHERE {ArtifactQuery.Q(c.Sql)} IS NOT NULL AND typeof({ArtifactQuery.Q(c.Sql)}) <> 'blob'";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        if (r.IsDBNull(0) || r.GetString(0) is not { Length: > 0 and <= 80 } v) continue;
                        if (Tail(v) is { } && PhoneValue().IsMatch(v)) phones.Add(v); // a sender is often a number
                        else if (kind == 1) names.Add(v);
                        else if (!Email().IsMatch(v)) ids.Add(v);
                    }
                }
            }
            catch (Microsoft.Data.Sqlite.SqliteException e) when (GlobalSearch.IsMissingTable(e)) { } // a table the report names but the database lacks
            catch (Microsoft.Data.Sqlite.SqliteException e) { unread.Add($"{a.Name} ({e.Message})"); }
        }
    }

    const int MaxRows = 200_000; // ponytail: bigger artifacts are logs, not people
    static readonly Dictionary<string, Pseudonymizer> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>1: a name column; 2: an identifier column (phone, username, id); 0: neither. In a chat only the sender and
    /// the chat's name count (its other columns are messages).</summary>
    static int Kind(ColumnInfo c, ArtifactInfo a, bool people)
    {
        if (c.IsMedia || c.IsDateTime) return 0;
        if (a.Conversation is { } v)
            return c.Sql == v.Sender || c.Sql == v.LabelColumn && v.LabelColumn != v.Discriminator ? 1 : 0;
        if (!people) return 0;
        if (AccountRoster.Secret.IsMatch(c.Display) || NotPeople().IsMatch(c.Display)) return 0;
        return NameColumn().IsMatch(c.Display) ? 1 : IdColumn().IsMatch(c.Display) ? 2 : 0;
    }

    /// <summary>Forgets the names read for a case (its AI base path), so the next request reads them again.</summary>
    public static void Forget(string aiStorePath)
    {
        lock (Cache) foreach (var k in Cache.Keys.Where(k => k == aiStorePath || k.StartsWith(aiStorePath + "|", StringComparison.OrdinalIgnoreCase)).ToList()) Cache.Remove(k);
    }

    [GeneratedRegex(@"contact|account|owner|profile|login|address ?book|participant|member", RegexOptions.IgnoreCase)] private static partial Regex PeopleArtifact();
    [GeneratedRegex(@"(?<![a-z])(name|full ?name|display ?name|first ?name|last ?name|given ?name|family ?name|nick ?name|surname|push ?name|contact|sender|author|participant)(?![a-z])", RegexOptions.IgnoreCase)] private static partial Regex NameColumn();
    [GeneratedRegex(@"(?<![a-z])(ids?|jid|lid|uid|username|user ?name|handle|alias|account|phone|phones|numbers?|mobile|tel)(?![a-z])", RegexOptions.IgnoreCase)] private static partial Regex IdColumn();
    [GeneratedRegex(@"(?<![a-z])(type|kind|status|state|app|package|bundle|service|provider|source|file|path|count|group ?id|row ?id)(?![a-z])", RegexOptions.IgnoreCase)] private static partial Regex NotPeople();
    [GeneratedRegex(@"^\+?[\d\s().\-]+$")] private static partial Regex PhoneValue();
    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}")] private static partial Regex Email();
    [GeneratedRegex(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){3,7}(?: ?[A-Z0-9]{1,3})?\b")] private static partial Regex Iban();
    [GeneratedRegex(@"(?<![\w#+.:/\-])(?:\+|00)?\d[\d \-.()]{7,18}\d(?![\w])")] private static partial Regex Phone();
    [GeneratedRegex(@"\b(EMAIL|IBAN|PHONE|ID|PERSON)_(\d+)\b")] private static partial Regex Placeholders();
    [GeneratedRegex(@"\[[^\[\]\s#]+#[^\[\]\s]+\]|\b(?:EMAIL|IBAN|PHONE|ID|PERSON)_\d+\b")] private static partial Regex Protected();
}
