"""LEXIS: every account of an app, for any artifact (spec 2026-11-09 multi-account, section B).

Shared by ALEAPP and iLEAPP (identical copies). plugin_loader passes every v2 artifact through wrap().
An artifact whose files carry two or more account IDs in their paths runs:
- once on all its files, as today (the control run, whose output is kept unless the split is proven);
- once per account ID, on that ID's files only;
- once on the files without an ID.
The split is kept only when the rows of the runs per account are exactly the rows of the control run,
as a multiset. Each row then gains Account ID and Account Source, in the control run's order.
Otherwise the output is the control run's, unchanged, and the log says why.
When the control run's rows carry a Source File column and each names exactly one of the files found (Telegram
Android names its cache4.db once it reads several), the account of a row is that file's, with no run per account:
the runs on one account's files would lack that column and could never match.

The account is read from the database's path, never from a sender (decision dec-account-da-database):
first the verified patterns below, each naming what the ID is; then a generic token (digits >= 5,
hex >= 16, account<N>) in an SQLite database's name or its two parent folders inside an app folder,
reported as not identified. A 10- or 13-digit Unix time, or an 8- or 14-digit date, between 2000 and
2039 is not an account.

Left as today: an artifact whose output already has an account column (the reader's rule), a v1 or
four-parameter artifact, a streamed (ArtifactResult) or HTML-pair result, and any error of this layer.

Authors: @G33KF, Claude
"""

import collections
import datetime
import inspect
import re
import types

from scripts.ilapfuncs import artifact_processor, logfunc

# The reader's rule for an account column (src/AleappReader.Core/Conversations.cs, AccountColumn)
ACCOUNT_COLUMN = re.compile(r'^((account|owner|local account)[ _]?(id|uin|jid)|account[ _]?slot|backup|sim|'
                            r'destination caller id)$', re.I)
SIDECAR = re.compile(r'-(?:wal|shm|journal)$')
# An app's data folder: Android data/data, data/user[_de]/N and Android/data (a package has a dot); iOS app,
# extension and app group containers; iTunes backup domains
APP_FOLDER = re.compile(r'/(?:data/(?:data|user(?:_de)?/\d+)|Android/(?:data|media))/[A-Za-z]\w*(?:\.\w+)+/|'
                        r'/Containers/(?:Data/(?:Application|PluginKitPlugin)|Shared/AppGroup)/[0-9A-Fa-f-]{36}/|'
                        r'/AppDomain(?:Group|Plugin)?-[^/]+/')
# (path pattern with the ID as group 1, what the ID is): the account per the LEAPP module, the client or real
# data, each listed in the spec's table of verified patterns
VERIFIED = (
    (re.compile(r'/com\.facebook\.(?:orca|katana|mlite)/(?:[^/]+/)*(?:msys_database_|ssus\.)(\d{5,})'),
     'Facebook user ID'),
    (re.compile(r'/com\.facebook\.(?:orca|katana)/app_mib_msys/v2/(\d{5,})/'), 'Facebook user ID'),
    (re.compile(r'/com\.instagram\.android/databases/[^/]*_(\d{5,})(?:\.db)?$'), 'Instagram user ID'),
    (re.compile(r'/com\.(?:zhiliaoapp\.musically|ss\.android\.ugc\.trill)/databases/(?:biz_2_)?(\d{5,})_im\.db$'),
     'TikTok uid'),
    (re.compile(r'/org\.telegram\.messenger[\w.]*/files/account(\d+)/'), 'Telegram account slot, not an ID'),
    (re.compile(r'/org\.telegram\.messenger[\w.]*/shared_prefs/userconfig(\d)\.xml$'), 'Telegram account slot, not an ID'),
    (re.compile(r'/telegram-data/account-(\d+)/'), 'Telegram account record ID, not the user ID'),
    (re.compile(r'/com\.tencent\.mm/MicroMsg/([0-9a-f]{32})/'), 'WeChat account folder, md5 of mm and the uin'),
    (re.compile(r'/Documents/([0-9a-f]{32})/DB/'), 'WeChat account folder, MD5 of the account'),
    (re.compile(r'/com\.discord/.*@account\.(\d{5,})'), 'Discord user ID'),
)
# Telegram Android keeps account slot 0 in files/ itself and in shared_prefs/userconfing.xml, the other slots in
# files/account<N> and userconfig<N>.xml (Telegram-Android UserConfig.getPreferences, MessagesStorage)
TELEGRAM_SLOT_0 = re.compile(r'/org\.telegram\.messenger[\w.]*/(?:files/(?:cache4|file_to_path)\.db|'
                             r'shared_prefs/userconfing\.xml)$')
# A column naming, on each row, the database the row was read from
SOURCE_COLUMN = re.compile(r'^source[ _]?file$', re.I)
TOKEN = re.compile(r'(?<![0-9A-Za-z])(account\d+|\d{5,}|[0-9A-Fa-f]{16,})(?![0-9A-Za-z])')
SQLITE = b'SQLite format 3\x00'
FIRST_2000, FIRST_2040 = 946684800, 2208988800


def _instant(token):
    """True for a Unix time in seconds or milliseconds, or a date YYYYMMDD[hhmmss], from 2000 to 2039."""
    if not token.isdigit():
        return False
    if len(token) in (10, 13):
        return FIRST_2000 <= int(token[:10]) < FIRST_2040
    if len(token) in (8, 14):
        try:
            when = datetime.datetime.strptime(token, '%Y%m%d' if len(token) == 8 else '%Y%m%d%H%M%S')
        except ValueError:
            return False
        return 2000 <= when.year < 2040
    return False


def _sqlite(path):
    try:
        with open(path, 'rb') as handle:
            return handle.read(16) == SQLITE
    except OSError:
        return False


def _piece(path, start, end):
    """The path from the app folder (or the ID segment's parent) to the segment holding the ID, as <ID>."""
    folders = list(APP_FOLDER.finditer(path[:start]))
    if folders:
        begin = folders[-1].end()
    else:
        begin = path.rfind('/', 0, max(path.rfind('/', 0, start), 0)) + 1
    stop = path.find('/', end)
    return path[begin:start] + '<ID>' + path[end:len(path) if stop < 0 else stop]


def account_of(path):
    """(ID, Account Source) of the account a file belongs to, read from its path; None when there is none."""
    path = SIDECAR.sub('', str(path).replace('\\', '/'))
    for pattern, what in VERIFIED:
        found = pattern.search(path)
        if found:
            return found.group(1), f'Path {_piece(path, *found.span(1))} ({what})'
    if TELEGRAM_SLOT_0.search(path):
        return '0', 'Path files/ or shared_prefs/userconfing.xml, no account folder (Telegram account slot, not an ID)'
    folders = list(APP_FOLDER.finditer(path))
    if not folders:
        return None
    offset = len(path)
    for name in reversed(path[folders[-1].end():].split('/')[-3:]):   # the database's name, then two parents
        offset -= len(name)
        token = next((t for t in TOKEN.finditer(name) if not _instant(t.group(1))), None)
        if token:
            if not _sqlite(path):
                return None
            start, end = offset + token.start(1), offset + token.end(1)
            return token.group(1), f'Path token {_piece(path, start, end)} (not identified)'
        offset -= 1   # the '/' before the name
    return None


def _run(inner, context, files, subset):
    """The rows of inner run on subset alone; files_found is restored after."""
    context.set_files_found(subset)
    context._filename_lookup_map = {}   # pylint: disable=protected-access
    try:
        result = inner(context)
    finally:
        context.set_files_found(files)
        context._filename_lookup_map = {}   # pylint: disable=protected-access
    if not (isinstance(result, tuple) and len(result) == 3 and isinstance(result[1], list)):
        raise ValueError('a run per account gave no list of rows')
    return result[1]


def _owners_by_source(headers, rows, files, accounts):
    """(Account ID, Account Source) of each row from the database its Source File column names, or None unless
    every row names exactly one of the files found."""
    names = [str(h[0] if isinstance(h, tuple) else h).strip() for h in headers]
    at = next((i for i, name in enumerate(names) if SOURCE_COLUMN.match(name)), None)
    if at is None:
        return None
    paths = {f: str(f).replace('\\', '/') for f in files}
    owners, found = [], {}
    for row in rows:
        named = str(row[at]).replace('\\', '/').strip('/') if at < len(row) and row[at] else ''
        if named not in found:
            hits = [f for f, p in paths.items() if named and (p == named or p.endswith('/' + named))]
            if len(hits) != 1:
                return None
            found[named] = accounts[hits[0]] or ('', '')
        owners.append(found[named])
    return owners


def _split(inner, context, result):
    if not (isinstance(result, tuple) and len(result) == 3 and isinstance(result[1], list) and result[1]):
        return result   # streamed, an HTML pair, or no rows
    headers, rows, source = result
    if any(ACCOUNT_COLUMN.match(str(h[0] if isinstance(h, tuple) else h).strip()) for h in headers):
        return result
    files = list(context.get_files_found())
    accounts = {f: account_of(f) for f in files}
    ids = sorted({a[0] for a in accounts.values() if a})
    if len(ids) < 2:
        return result
    owners = _owners_by_source(headers, rows, files, accounts)
    if owners is not None:   # each row names its database: its account is that database's, no run per account
        counts = collections.Counter(key for key, _ in owners)
        if len(counts) < 2:
            return result
        logfunc('Accounts: split by account from the Source File column: '
                f'{len(counts)} groups of rows ({", ".join(map(str, counts.values()))})')
        return tuple(headers) + ('Account ID', 'Account Source'), [tuple(r) + o for r, o in zip(rows, owners)], source
    runs = []   # (Account ID, Account Source, rows)
    for key in ids + ([None] if None in accounts.values() else []):
        subset = [f for f in files if (accounts[f] or (None,))[0] == key]
        sources = '; '.join(sorted({accounts[f][1] for f in subset})) if key else ''
        runs.append((key or '', sources, _run(inner, context, files, subset)))
    whole = collections.Counter(map(repr, rows))
    parts = collections.Counter(repr(row) for _, _, part in runs for row in part)
    if parts != whole:
        logfunc(f'Accounts: not split by account: rows differ ({sum(parts.values())} vs {len(rows)})')
        return result
    counts = [len(part) for _, _, part in runs if part]
    if len(counts) < 2:
        return result
    owners = collections.defaultdict(collections.deque)
    for key, sources, part in runs:
        for row in part:
            owners[repr(row)].append((key, sources))
    logfunc(f'Accounts: split by account: {len(counts)} groups of rows ({", ".join(map(str, counts))})')
    return (tuple(headers) + ('Account ID', 'Account Source'),
            [tuple(row) + owners[repr(row)].popleft() for row in rows], source)


def split(inner, context):
    """inner(context) as today, or its rows per account (module docstring)."""
    result = inner(context)
    try:
        return _split(inner, context, result)
    except Exception as ex:   # pylint: disable=broad-exception-caught
        logfunc(f'Accounts: not split by account: {type(ex).__name__}: {ex}')
        return result


def wrap(func, name, info):
    """The artifact function func of artifact name, run per account; func unchanged when it cannot be.

    artifact_processor names the module, file and artifact from the inner function: the new inner keeps the
    original's globals (its __artifacts_v2__ holds name), module and file, and takes the artifact's name."""
    inner = getattr(func, '__wrapped__', None)
    if inner is None or len(inspect.signature(inner).parameters) != 1:
        return func
    go = split

    def run(context):
        return go(inner, context)

    code = run.__code__.replace(co_name=name, co_filename=inner.__code__.co_filename)
    new = types.FunctionType(code, inner.__globals__, name, None, run.__closure__)
    new.__qualname__, new.__doc__, new.__module__ = name, inner.__doc__, inner.__module__
    new.__dict__.update(inner.__dict__)
    wrapped = artifact_processor(new)
    wrapped.artifact_info = info
    return wrapped
