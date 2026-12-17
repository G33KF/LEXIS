using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core;

/// <summary>An artifact of a generated module: a table of a store read with its recipe.</summary>
public sealed record ModuleArtifact(string Key, string Name, UnparsedStore Store, RecipeTable Table);

/// <summary>A LEAPP module written from validated recipes, its test, and what it leaves out.</summary>
public sealed record GeneratedModule(string Tool, string FileName, string Code, string TestFileName, string Test,
    IReadOnlyList<ModuleArtifact> Artifacts, IReadOnlyList<string> Left);

/// <summary>What a LEAPP module needs to run (Task 101), read from its source.</summary>
public sealed record ModuleNeeds(IReadOnlyList<string> Keys, IReadOnlyList<string> Requirements, IReadOnlyList<string> Imports)
{
    public string Line(string tool) => Loc.T("Runs inside {0}, with its Python. Imports: {1}. Requirements it declares: {2}.", tool,
        Imports.Count == 0 ? "-" : string.Join(", ", Imports), Requirements.Count == 0 ? "-" : string.Join("; ", Requirements));
}

/// <summary>The module's rows of one artifact against those LEXIS reads with the recipe, row by row.</summary>
public sealed record ModuleCheck(ModuleArtifact Artifact, long Rows, long Compared, long Different, long Missing, long Unmatched, long Recovered,
    IReadOnlyList<string> NotCompared, IReadOnlyList<string> Differences)
{
    public bool Verified => Different == 0 && Missing == 0 && Unmatched == 0 && Compared == Rows;
    public string Line() => Loc.T("{0}: {1:N0} rows, {2:N0} the same, {3:N0} different, {4:N0} missing, {5:N0} the recipe does not read; {6:N0} recovered by carving (apart)",
        Artifact.Name, Rows, Compared - Different, Different, Missing, Unmatched, Recovered);
}

/// <summary>
/// Task 108 (spec task 5): a LEXIS module for ALEAPP or iLEAPP written from the validated recipes of an app's SQLite
/// stores, one artifact a table (Android through lexis_tables, so each Android user's store is read once and its deleted
/// records carved), with a test on a database built from the schema. LEXIS runs it with LEAPP (only that module, from a
/// folder of its own) on the same extraction and compares every row with the one the recipe reads: the module is
/// verified only when they are the same.
/// </summary>
public static class ModuleGenerator
{
    /// <summary>Decoders the module reads as LEXIS does, so their cells are compared; the others it reads its own way
    /// (plists as JSON, gzip and zlib inflated, protobuf and images in hex) and only whether a cell is empty is compared.</summary>
    static readonly HashSet<string> Same = [Blobs.Utf8, Blobs.Utf16, Blobs.Json, Blobs.Hex];

    /// <summary>A Python string literal: printable ASCII as is, everything else escaped by code point
    /// (a JSON string would write an emoji as two \u surrogates, which Python reads as two broken characters).</summary>
    public static string Py(string s) =>
        "\"" + string.Concat(s.EnumerateRunes().Select(r => r.Value switch
        {
            34 => "\\\"", 92 => "\\\\", // " and \
            >= 32 and < 127 => ((char)r.Value).ToString(),
            < 256 => $"\\x{r.Value:x2}",
            _ => $"\\U{r.Value:x8}",
        })) + "\"";

    static string Name(string s, int max)
    {
        var n = Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9]+", "_").Trim('_');
        return n.Length > max ? n[..max].TrimEnd('_') : n;
    }

    static string Hash(string s) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..6];

    static readonly Regex Guid = new("^[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}$");

    /// <summary>The glob of a store on any device: from the app's folder on (Android, an iTunes backup's domain), from the
    /// iOS container on with its id as * (Application/*/…), else the last folders; * at the end for its -wal and -journal.</summary>
    public static string PathOf(UnparsedStore s)
    {
        var parts = s.Device.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(p => Guid.IsMatch(p) ? "*" : p).ToList();
        var at = s.App == "" ? -1 : parts.FindLastIndex(p => p.Equals(s.App, StringComparison.OrdinalIgnoreCase));
        var box = Container(s);
        var from = at >= 0 ? at : box > 0 ? box - 1 : Math.Max(0, parts.Count - 4);
        return "*/" + string.Join('/', parts.Skip(from)) + "*";
    }

    /// <summary>The metadata iOS keeps in each container, naming the bundle (or app group) it belongs to.</summary>
    public const string ContainerMetadata = ".com.apple.mobile_container_manager.metadata.plist";

    static readonly HashSet<string> ContainerKinds = new(["Application", "AppGroup", "PluginKitPlugin"], StringComparer.OrdinalIgnoreCase);

    /// <summary>The index of the container id in the store's device path (the last GUID folder under Application, AppGroup or
    /// PluginKitPlugin), -1 when it is in none.</summary>
    static int Container(UnparsedStore s)
    {
        var raw = s.Device.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = raw.Length - 2; i > 0; i--)
            if (Guid.IsMatch(raw[i]) && ContainerKinds.Contains(raw[i - 1])) return i;
        return -1;
    }

    /// <summary>The glob of the container metadata of an iOS store whose app is not in its path, so the module keeps only the
    /// files of the app's containers (Task 176: a container id as * matches every app's); null when its path names the app
    /// or it is in no container.</summary>
    public static string? MetadataOf(UnparsedStore s)
    {
        var box = Container(s);
        if (s.App == "" || box < 0) return null;
        var parts = s.Device.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(p => p.Equals(s.App, StringComparison.OrdinalIgnoreCase))) return null;
        return $"*/{parts[box - 1]}/*/{ContainerMetadata}";
    }

    /// <summary>The module of <paramref name="app"/> from the validated recipes of its SQLite stores; another kind of
    /// store is left out, said in Left.</summary>
    public static GeneratedModule Generate(string tool, string app, IReadOnlyList<(UnparsedStore Store, Recipe Recipe)> stores, string date)
    {
        var ios = tool == "ileapp";
        var left = new List<string>();
        var artifacts = new List<ModuleArtifact>();
        var title = stores.Select(s => s.Recipe.Title).FirstOrDefault(t => t != "") ?? (app == "" ? Loc.T("unknown app") : app);
        var description = stores.Select(s => s.Recipe.Description).FirstOrDefault(t => t != "") ?? "";
        foreach (var (st, r) in stores)
        {
            if (st.Type != UnparsedStores.Sqlite) { left.Add(Loc.T("{0}: not a SQLite database, read by LEXIS only", st.Path)); continue; }
            foreach (var t in r.Tables)
                artifacts.Add(new($"lexis_ai_{Name(app, 28)}_{Name(t.Table, 20)}_{Hash(st.Path + ":" + t.Table)}",
                    $"{title} - {t.Artifact}", st, t));
        }
        var file = $"LEXIS_AI_{Regex.Replace(app == "" ? "unknown" : app, "[^A-Za-z0-9]+", "_").Trim('_')}.py";
        var b = new StringBuilder();
        b.Append("# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE\n")
         .Append("\"\"\"LEXIS AI: ").Append(Doc(title)).Append(" (").Append(Doc(app)).Append("), written by LEXIS on ").Append(date)
         .Append(" from the recipes the examiner validated. Every value\nis read from the store; times with the epoch and unit of the recipe; ")
         .Append("blobs with its decoders (protobuf and images in hex).\n")
         .Append("Requirements: runs inside ").Append(ios ? "iLEAPP" : "ALEAPP").Append(" (its own Python); Python standard library and the LEAPP's scripts only, no package to install.\"\"\"\n")
         .Append("import json\n").Append(ios ? "import os\n" : "").Append("import plistlib\nimport sqlite3\nimport zlib\n")
         .Append("from datetime import datetime, timedelta, timezone\nfrom decimal import Decimal\nfrom xml.etree import ElementTree\n\n")
         .Append("__artifacts_v2__ = {\n");
        foreach (var a in artifacts)
        {
            var notes = $"Written by LEXIS from the recipe of {a.Store.Device}, table {a.Table.Table}, validated by the examiner" +
                        (a.Table.Notes != "" ? ": " + a.Table.Notes : "") + ". Each value is read as stored.";
            b.Append("    ").Append(Py(a.Key)).Append(": {\n")
             .Append("        'name': ").Append(Py(a.Name)).Append(",\n")
             .Append("        'description': ").Append(Py(description.Length > 300 ? description[..300] : description)).Append(",\n")
             .Append("        'author': '@G33KF, Claude', 'creation_date': ").Append(Py(date)).Append(", 'last_update_date': ").Append(Py(date)).Append(",\n")
             .Append("        'requirements': 'none', 'category': ").Append(Py(a.Table.Category ?? MacroCategories.Other.Name)).Append(",\n")
             .Append("        'notes': ").Append(Py(notes)).Append(",\n")
             .Append("        'paths': (").Append(Py(PathOf(a.Store))).Append(ios && MetadataOf(a.Store) is { } meta ? ", " + Py(meta) : "")
             .Append(",), 'output_types': 'standard', 'artifact_icon': 'database'},\n");
        }
        b.Append("}\n\n")
         .Append("from scripts.ilapfuncs import artifact_processor, logfunc, open_sqlite_db_readonly  # pylint: disable=wrong-import-position,unused-import\n");
        if (!ios)
            b.Append("from scripts.lexis_artifacts.lexis_common import HERE, load  # pylint: disable=wrong-import-position\n\n")
             .Append("tables = load(HERE / 'lexis_tables.py', ").Append(Py("lexis_tables_helper_ai_" + Hash(file))).Append(")\n");
        b.Append(Helpers);
        if (ios) b.Append(IosRun);
        for (var i = 0; i < artifacts.Count; i++)
        {
            var a = artifacts[i];
            var heads = new List<string> { "'Row'" };
            var cells = new List<string> { "_shown(r[0])" };
            // LAVA names a column by its header sanitized: two labels must not end as one column
            var used = new HashSet<string>(StringComparer.Ordinal) { "row", "flags", "source_file" };
            string Unique(string l) { var n = l; for (var k = 2; !used.Add(Sql(n)); k++) n = $"{l} {k}"; return n; }
            for (var c = 0; c < a.Table.Columns.Count; c++)
            {
                var col = a.Table.Columns[c];
                var label = Unique(col.Label);
                if (col.Epoch is not null)
                {
                    heads.Add($"({Py(label)}, 'datetime')");
                    heads.Add(Py(Unique(label + " (as stored)")));
                    cells.Add($"*_time(r[{c + 1}], {Py(col.Epoch)}, {Py(col.Unit ?? "s")}, {Py(label)}, flags)");
                }
                else
                {
                    heads.Add(Py(label));
                    cells.Add(col.Decode is { } d ? $"_decode(r[{c + 1}], {Py(d)}, {Py(label)}, flags)" : $"_shown(r[{c + 1}])");
                }
            }
            heads.Add("'Flags'");
            var wanted = "(" + string.Join(", ", a.Table.Columns.Select(c => Py(c.Column))) + ",)";
            b.Append($"\n\n_H{i} = (").Append(string.Join(", ", heads)).Append(")\n")
             .Append($"_C{i} = {wanted}\n\n\n")
             .Append($"def _row{i}(context, r):  # pylint: disable=unused-argument\n")
             .Append("    flags = []\n")
             .Append("    return (").Append(string.Join(", ", cells)).Append(", '; '.join(flags))\n");
            var db = Py(Path.GetFileName(a.Store.Path));
            if (ios)
                b.Append("\n\n@artifact_processor\n").Append($"def {a.Key}(context):\n")
                 .Append($"    return _run(context, {db}, {Py(a.Table.Table)}, _C{i}, _H{i}, _row{i}")
                 .Append(MetadataOf(a.Store) is null ? "" : ", " + Py(a.Store.App)).Append(")\n");
            else
                b.Append($"\n\ntables.table_artifact(globals(), {Py(a.Key)}, {db}, _H{i},\n")
                 .Append($"                      lambda db: _select(db, {Py(a.Table.Table)}, _C{i}), _row{i}, {Py(title)})\n");
        }
        return new(tool, file, b.ToString(), "test_" + file.ToLowerInvariant(), TestOf(file, title, artifacts), artifacts, left);
    }

    /// <summary>A header as LAVA names its column (sanitize_sql_name).</summary>
    static string Sql(string h) => Regex.Replace(Regex.Replace(h, @"[^\w\s]", ""), @"\s+", "_").ToLowerInvariant();

    static string Doc(string s) => s.Replace("\\", "/").Replace("\"\"\"", "'''");

    const string Helpers = """"


_START = {'unix': datetime(1970, 1, 1, tzinfo=timezone.utc), 'mac': datetime(2001, 1, 1, tzinfo=timezone.utc),
          'webkit': datetime(1601, 1, 1, tzinfo=timezone.utc)}
_MICRO = {'s': Decimal(1000000), 'ms': Decimal(1000), 'us': Decimal(1), 'ns': Decimal('0.001')}
_LOW = datetime(2000, 1, 1, tzinfo=timezone.utc)
_MAX = 65536


def _q(name):
    return '"' + str(name).replace('"', '""') + '"'


def _select(db, table, wanted):
    """The row id (the order read for a table without one) and each wanted column; NULL for one the table lacks."""
    have = {row[1] for row in db.execute(f'PRAGMA table_info({_q(table)})')}
    cols = ', '.join(_q(c) if c in have else 'NULL' for c in wanted)
    try:
        db.execute(f'SELECT rowid FROM {_q(table)} LIMIT 0')
        key = 'rowid'
    except sqlite3.Error:
        key = 'ROW_NUMBER() OVER ()'
    return f'SELECT {key}, {cols} FROM {_q(table)}'


def _shown(value):
    if value is None:
        return ''
    if isinstance(value, bytes):
        return f'<blob {len(value):,} bytes>'
    return str(value)


def _cut(text):
    return text[:_MAX] + '…' if len(text) > _MAX else text


def _hex(raw):
    return _cut(raw[:_MAX // 2].hex() + ('…' if len(raw) > _MAX // 2 else ''))


def _time(value, epoch, unit, label, flags):
    """(the time, the value as stored); a value that is not a plausible time (before 2000, or a year ahead) flagged."""
    shown = _shown(value)
    if shown in ('', '0'):
        return '', shown
    try:
        at = _START[epoch] + timedelta(microseconds=int(Decimal(shown.strip()) * _MICRO[unit]))
    except (ArithmeticError, ValueError, KeyError):  # ArithmeticError: InvalidOperation, Overflow, decimal.Overflow
        at = None
    if at is None or at < _LOW or at > datetime.now(timezone.utc) + timedelta(days=366):
        flags.append(f'{label}: not a plausible time as {epoch} {unit}')
        return '', shown
    return at, shown


def _strict(text):
    return None if any(ch < ' ' and ch not in '\t\r\n' for ch in text) else text


def _decode(value, decoder, label, flags):
    """The value read with the recipe's decoder; when it is not one, in hex and flagged."""
    if value is None:
        return ''
    raw = value if isinstance(value, bytes) else str(value).encode('utf-8')
    text = None
    try:
        if decoder == 'text-utf8':
            text = _strict(raw.decode('utf-8'))
        elif decoder == 'text-utf16' and len(raw) % 2 == 0:
            text = _strict(raw.decode('utf-16-le'))
        elif decoder == 'json':
            text = _strict(raw.decode('utf-8'))
            if text is not None:
                json.loads(text.lstrip('﻿'))
        elif decoder == 'hex':
            return _hex(raw)
        elif decoder in ('bplist', 'xml'):
            # a plist only when it says so (as the reader's PlistTree.IsPlist): plistlib reads any '<?xml' text as one
            if raw[:8] == b'bplist00' or b'<plist' in raw[:512]:
                text = json.dumps(plistlib.loads(raw), default=str, ensure_ascii=False)
            elif decoder == 'xml':
                text = raw.decode('utf-8')
                ElementTree.fromstring(text)
        elif decoder in ('gzip', 'zlib'):
            # at most 16 MB, as the reader (Blobs.Inflate): more is left in hex and flagged, not inflated in memory
            inner = zlib.decompressobj(31 if decoder == 'gzip' else 15).decompress(raw, 16 * 1024 * 1024 + 1)
            if len(inner) > 16 * 1024 * 1024:
                raise ValueError('over 16 MB inflated')
            try:
                text = f'{decoder} ({len(inner):,} bytes): ' + inner.decode('utf-8')
            except UnicodeDecodeError:
                text = f'{decoder} ({len(inner):,} bytes): ' + _hex(inner)
    except Exception:  # pylint: disable=broad-exception-caught  # a value the decoder cannot read is shown in hex and flagged; no cell stops the table
        text = None
    if text is None:
        if decoder not in ('protobuf', 'image'):
            flags.append(f'{label}: not {decoder}, shown in hex')
        return _hex(raw)
    return _cut(text)
"""";

    const string IosRun = """


_MCM = '.com.apple.mobile_container_manager.metadata.plist'


def _containers(context):
    # the bundle (or app group) each container belongs to, as its metadata names it
    found = {}
    for path in map(str, context.get_files_found()):
        if os.path.basename(path) == _MCM:
            try:
                with open(path, 'rb') as f:
                    found[os.path.normpath(os.path.dirname(path))] = str(plistlib.load(f).get('MCMMetadataIdentifier', ''))
            except (OSError, ValueError, AttributeError, TypeError):  # a metadata that cannot be read names no app: its container is left out
                found[os.path.normpath(os.path.dirname(path))] = ''
    return found


def _names(owner, app):
    # the app itself, an extension of it (bundle.x) or its app group (group.bundle...)
    owner = owner.lower()
    return owner in (app, 'group.' + app) or owner.startswith((app + '.', 'group.' + app + '.'))


def _owned(containers, path, app):
    path, app = os.path.normpath(path), app.lower()
    for folder, owner in containers.items():
        if path.startswith(folder + os.sep):
            return _names(owner, app)
    # no metadata: a backup names the container by its bundle (Application/<bundle>/...)
    parts = path.split(os.sep)
    return any(_names(parts[i], app) for i in range(1, len(parts))
               if parts[i - 1].lower() in ('application', 'appgroup', 'pluginkitplugin'))


def _run(context, name, table, wanted, headers, row, app=None):
    rows, sources = [], []
    containers = _containers(context) if app else {}
    for path in map(str, context.get_files_found()):
        if os.path.basename(path) != name:
            continue
        if app and not _owned(containers, path, app):
            logfunc(f'LEXIS AI: {context.get_relative_path(path)}: not in a container of {app}, skipped')
            continue
        db = open_sqlite_db_readonly(path)
        if db is None:
            continue
        try:
            found = db.execute(_select(db, table, wanted)).fetchall()
        except sqlite3.Error as ex:
            logfunc(f'LEXIS AI: {context.get_relative_path(path)}: {ex}')
            continue
        finally:
            db.close()
        sources.append(path)
        rows += [tuple(row(context, r)) + (context.get_relative_path(path),) for r in found]
    return tuple(headers) + ('Source File',), rows, '\n'.join(sources)
""";

    static string TestOf(string file, string title, IReadOnlyList<ModuleArtifact> artifacts)
    {
        var b = new StringBuilder();
        b.Append("\"\"\"LEXIS AI: ").Append(Doc(title)).Append(": each table of the module read from a database built from the columns of its\n")
         .Append("recipe (no real data): one row, one cell for each header.\"\"\"\n")
         .Append("import importlib.util\nimport os\nimport pathlib\nimport sqlite3\nimport sys\nimport tempfile\nimport unittest\n\n")
         .Append("HERE = pathlib.Path(__file__).resolve().parent\n")
         .Append("sys.path.insert(0, os.environ.get('LEAPP_ROOT') or str(HERE.parents[2]))  # the LEAPP folder, for scripts.*\n")
         .Append("SPEC = importlib.util.spec_from_file_location('lexis_ai_module', HERE / ").Append(Py(file)).Append(")\n")
         .Append("MODULE = importlib.util.module_from_spec(SPEC)\nSPEC.loader.exec_module(MODULE)\n")
         .Append("TABLES = (").Append(string.Join(", ", artifacts.Select((a, i) => $"({Py(a.Table.Table)}, {i})"))).Append(",)\n\n\n")
         .Append("class GeneratedModuleTest(unittest.TestCase):\n")
         .Append("    def test_each_table_reads_a_row_with_every_header(self):\n")
         .Append("        with tempfile.TemporaryDirectory() as folder:\n")
         .Append("            for table, i in TABLES:\n")
         .Append("                wanted, headers, row = getattr(MODULE, f'_C{i}'), getattr(MODULE, f'_H{i}'), getattr(MODULE, f'_row{i}')\n")
         .Append("                db = sqlite3.connect(os.path.join(folder, f'{i}.db'))\n")
         .Append("                quoted = ', '.join(MODULE._q(c) for c in wanted)  # pylint: disable=protected-access\n")
         .Append("                db.execute(f'CREATE TABLE {MODULE._q(table)} ({quoted})')  # pylint: disable=protected-access\n")
         .Append("                db.execute(f'INSERT INTO {MODULE._q(table)} VALUES ({\", \".join(\"?\" * len(wanted))})', ['1'] * len(wanted))  # pylint: disable=protected-access\n")
         .Append("                rows = [row(None, r) for r in db.execute(MODULE._select(db, table, wanted))]  # pylint: disable=protected-access\n")
         .Append("                db.close()\n")
         .Append("                self.assertEqual(1, len(rows))\n")
         .Append("                self.assertEqual(len(headers), len(rows[0]))\n\n\n")
         .Append("if __name__ == '__main__':\n    unittest.main()\n");
        return b.ToString();
    }

    static bool Near(string a, string b) =>
        a == b || double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                  && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y;

    static string Tail(string p) => p.Replace('\\', '/').TrimStart('/');

    /// <summary>The rows of the artifact in the module's LAVA database against every row the recipe reads from the
    /// store: matched by row id within the store's file, each cell compared after the same formatting (times as the
    /// second they are, numbers as numbers); the rows carving recovered counted apart.</summary>
    public static ModuleCheck Compare(string lavaDb, ModuleArtifact a, OpenedStore s)
    {
        var reading = Recipe.Read(s, a.Table);
        var n = reading.Headers.Count - 1;   // the flags are in the reader's language: not compared
        // what each cell is: 0 compared as text, 1 a decoded time, 2 compared only as empty or not
        var kind = new int[n];
        for (int c = 0, h = 1; c < a.Table.Columns.Count; c++, h++)
        {
            var col = a.Table.Columns[c];
            if (col.Epoch is not null) kind[h++] = 1;
            else if (col.Decode is { } d && !Same.Contains(d)) kind[h] = 2;
        }
        var notCompared = a.Table.Columns.Where(c => c.Epoch is null && c.Decode is { } d && !Same.Contains(d)).Select(c => c.Label).ToList();
        using var con = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = lavaDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        con.Open();
        var names = new List<string>();
        using (var p = con.CreateCommand())
        {
            p.CommandText = $"PRAGMA table_info({ArtifactQuery.Q(a.Key)})";
            using var r = p.ExecuteReader();
            while (r.Read()) names.Add(r.GetString(1));
        }
        var module = new Dictionary<string, object?[]>(StringComparer.Ordinal);
        long unmatched = 0, recovered = 0;
        var tail = Tail(a.Store.Path);
        if (names.Count > n)
        {
            var (source, status) = (names.IndexOf("source_file"), names.IndexOf("record_status"));
            using var q = con.CreateCommand();
            q.CommandText = $"SELECT * FROM {ArtifactQuery.Q(a.Key)}";
            using var r = q.ExecuteReader();
            while (r.Read())
            {
                var v = new object?[r.FieldCount];
                for (var i = 0; i < v.Length; i++) v[i] = r.IsDBNull(i) ? null : r.GetValue(i);
                var file = source < 0 ? "" : Tail(Convert.ToString(v[source], CultureInfo.InvariantCulture) ?? "");
                if (source >= 0 && !(tail.EndsWith(file, StringComparison.Ordinal) || file.EndsWith(tail, StringComparison.Ordinal))) continue;
                if (status >= 0 && Convert.ToString(v[status], CultureInfo.InvariantCulture) is { Length: > 0 }) { recovered++; continue; }
                if (!module.TryAdd(OpenedStore.Shown(v[0]), v)) unmatched++;
            }
        }
        long rows = 0, compared = 0, different = 0, missing = 0;
        var diffs = new List<string>();
        foreach (var row in reading.Rows)
        {
            rows++;
            if (!module.Remove(row.Cells[0], out var m)) { missing++; continue; }
            compared++;
            var same = true;
            for (int h = 1, t = 0; h < n; h++)
            {
                var mine = row.Cells[h];
                var theirs = OpenedStore.Shown(m[h]);
                var ok = kind[h] switch
                {
                    1 => row.Seconds[t++] is { } sec ? theirs == sec.ToString(CultureInfo.InvariantCulture) : theirs == "",
                    2 => (mine == "") == (theirs == ""),
                    _ => Near(mine, theirs),
                };
                if (ok) continue;
                same = false;
                if (diffs.Count < 20) diffs.Add(Loc.T("Row {0}, {1}: LEXIS \"{2}\", module \"{3}\"", row.Cells[0], reading.Headers[h], Short(mine), Short(theirs)));
            }
            if (!same) different++;
        }
        return new(a, rows, compared, different, missing, unmatched + module.Count, recovered, notCompared, diffs);
    }

    static string Short(string s) => s.Length > 80 ? s[..80] + "…" : s;

    /// <summary>The folder of the modules installed into this LEXIS for <paramref name="tool"/>: LEAPP loads it beside its
    /// own on every processing (--custom_artifacts_path).</summary>
    public static string InstalledFolder(string tool) => Path.Combine(TagStore.LocalFolder("leapp_modules"), tool);

    /// <summary>Task 101: what a LEAPP module needs, read from its source: the keys of its __artifacts_v2__, the requirements
    /// it declares and the modules it imports (their first name), each sorted.</summary>
    public static ModuleNeeds Needs(string code)
    {
        var at = code.IndexOf("__artifacts_v2__", StringComparison.Ordinal);
        var end = at < 0 ? -1 : code.IndexOf("\n}", at, StringComparison.Ordinal);
        var block = at < 0 ? "" : end < 0 ? code[at..] : code[at..end];
        var keys = Regex.Matches(block, @"^ {4}(['""])([A-Za-z_]\w*)\1\s*:\s*\{", RegexOptions.Multiline).Select(m => m.Groups[2].Value);
        var req = Regex.Matches(block, @"['""]requirements['""]\s*:\s*(['""])(.*?)\1").Select(m => m.Groups[2].Value.Trim()).Where(r => r != "");
        var imports = Regex.Matches(code, @"^[ \t]*(?:from[ \t]+([\w.]+)[ \t]+import|import[ \t]+([\w.]+(?:[ \t]*,[ \t]*[\w.]+)*))", RegexOptions.Multiline)
            .SelectMany(m => (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Split(','))
            .Select(n => n.Trim().Split('.')[0]).Where(n => n != "");
        static IReadOnlyList<string> Sorted(IEnumerable<string> s) => [.. s.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        return new(Sorted(keys), Sorted(req), Sorted(imports));
    }

    /// <summary>The line of a LEAPP run saying <paramref name="fileName"/> was not loaded (an import it lacks, a syntax
    /// error) or an artifact of it has no function; null when it loaded.</summary>
    public static string? NotLoaded(string fileName, IEnumerable<string> log) =>
        log.FirstOrDefault(l => l.Contains("skipped plugin " + fileName, StringComparison.Ordinal)
                                || l.Contains("No matching function found", StringComparison.Ordinal)
                                && l.Contains("'" + Path.GetFileNameWithoutExtension(fileName) + "'", StringComparison.Ordinal));

    /// <summary>The installed folder when it holds a module, else null.</summary>
    public static string? Installed(string tool) =>
        InstalledFolder(tool) is var d && Directory.Exists(d) && Directory.EnumerateFiles(d, "*.py").Any() ? d : null;

    /// <summary>The LEAPP input type of an extraction path: a folder, a zip, a tar or a tar.gz; null for another.</summary>
    public static string? InputType(string input) =>
        Directory.Exists(input) ? "fs"
        : input.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip"
        : input.EndsWith(".tar", StringComparison.OrdinalIgnoreCase) ? "tar"
        : input.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase) || input.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase) ? "gz"
        : null;
}
