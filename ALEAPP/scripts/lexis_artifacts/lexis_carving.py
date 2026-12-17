# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""Deleted records of an artifact, read with the artifact's own query (LEXIS helper, no artifacts).

scripts/lexis_artifacts/sqlite_carver.py recovers the records of every table of a database that a query no
longer returns: older versions of pages kept by the main file and the write-ahead log, the free
space of pages and the freed pages of the freelist. Here each record is classified against the
active database (classify):
  present  - a row with the same values in a UNIQUE index (or in the same index of an `others`
             database, e.g. a decrypted backup): left out;
  reused   - its row id is live but the row there is another record (the caller's `identity`
             columns differ, and the table is not AUTOINCREMENT): a deleted record, read under a
             negative row id like every record whose row id was lost or is taken;
  earlier  - an older version of a live row (a TEXT column differs): an edit, never a deletion,
             shown as the live row's Edit History;
  deleted  - anything else. A freelist record attributed by shape alone is only ever deleted.
A record with NULL in a NOT NULL column was never a row of its table; with the freelist records
no single table can claim it goes to `unattributed`. Ambiguity resolves towards "present".

The deleted records of a table are written into a private copy of the database in place of that
table's rows, and the standard function runs unchanged on the copy, so each app's own rules read
them (joins with the live tables included). Only the tables the function reads are tried. A row
that only fills empty cells of a row already returned is not a new row (live rows are never
enriched); a table whose records change rows in any other way is a lookup table and is skipped.
When the artifact's own code fails on the records of a tier (a NULL or a value it does not expect in
a carved record), the records it fails on are found by halving the group and listed as unattributed
with the reason; the others are read as usual.
When two or more tables gave records, or a chat table did, one more run reads all of them
together, so a deleted chat comes back with its deleted messages; each row then names the tables
whose records it needs (leave-one-out) and the reliability of each. A live message whose chat
alone was carved is 'Chat deleted', never 'Deleted'. Every row is reported once, never one equal
to a live row. The evidence is never written: copies live in a temporary folder
in the report folder, removed at exit.

Reliability, per record, from how the carver found it (TIERS). Known limit: a chat record whose
row id was lost cannot be joined to its messages (KNOWN_LIMIT).
"""
import atexit
import collections
import hashlib
import os
import re
import shutil
import sqlite3
import tempfile
import time
import types
from pathlib import Path
from urllib.parse import unquote

from scripts.context import Context
from scripts.ilapfuncs import logfunc
from scripts.lexis_artifacts.lexis_common import is_sqlite
from scripts.lexis_artifacts.sqlite_carver import carve

TIERS = {'high': 'high, an older version of a page with its row id',
         'medium': 'medium, free space of a page with its row id',
         'low': 'low, free space with the row id lost or the record truncated',
         'freelist': 'low, a freed page whose record fits this table only (attributed by its shape)',
         'reused': 'low, its row id now holds another record (read under a new row id)'}
_RANK = {'high': 0, 'medium': 1, 'low': 2, 'freelist': 3, 'reused': 4}
_AMBIGUOUS = 'low, a freed page whose record fits more than one table'
KNOWN_LIMIT = 'A chat record whose row id was lost cannot be joined to its messages.'
_SIDECARS = ('-wal', '-shm', '-journal')
_MARK = re.compile('⁣(\\d+)⁣')
_CHAT_RECORDS = 100  # ponytail: one run per deleted chat record to count its messages; above this, not counted
_SPLIT_RUNS = 64  # ponytail: runs to find the records an artifact fails on; past it the rest is listed untried
_CARVED = {}
_TEMP = []


def temp():
    if not _TEMP:
        try:  # under the report: a run killed before atexit leaves the plaintext copies in its case, not in %TEMP%
            base = Context.get_output_params().output_folder_base
        except ValueError:
            base = None
        _TEMP.append(tempfile.mkdtemp(prefix='lexis_carving_', dir=base))
        atexit.register(shutil.rmtree, _TEMP[0], True)
    return _TEMP[0]


def _q(name):
    return '"' + str(name).replace('"', '""') + '"'


def _connect(path):
    """Read-only with the write-ahead log applied; ignoring the log when it cannot be read. A file in WAL
    mode with no -wal or -journal beside it is opened immutable only, as ilapfuncs.get_sqlite_db_uri_query
    does, so SQLite creates no empty -wal and -shm beside the staged copy."""
    uri = Path(path).resolve().as_uri()
    modes = ('mode=ro', 'immutable=1')
    try:
        with open(path, 'rb') as handle:
            if handle.read(20)[18:20] == b'\x02\x02' and not any(os.path.exists(path + s) for s in ('-wal', '-journal')):
                modes = ('immutable=1',)
    except OSError:
        pass
    for mode in modes:
        try:
            conn = sqlite3.connect(f'{uri}?{mode}', uri=True)
            conn.execute('SELECT count(*) FROM sqlite_master').fetchone()
            return conn
        except sqlite3.Error:
            continue
    return None


def tier(record):
    if record.get('tier'):
        return record['tier']
    if record['rowid'] is None or record['truncated']:
        return 'low'
    return 'high' if record['kind'] == 'older page version' else 'medium'


def _keys(conn, table):
    """Row ids (None when they cannot be read) and the value tuples of every UNIQUE index of a table."""
    try:
        rowids = {r[0] for r in conn.execute(f'SELECT rowid FROM {_q(table)}')}
    except sqlite3.Error:
        rowids = None
    uniques = []
    try:
        for index in conn.execute(f'PRAGMA index_list({_q(table)})').fetchall():
            if not index[2]:
                continue
            cols = [c[2] for c in conn.execute(f'PRAGMA index_info({_q(index[1])})')]
            if cols and None not in cols:
                values = {tuple(r) for r in conn.execute(f'SELECT {", ".join(map(_q, cols))} FROM {_q(table)}')}
                uniques.append((tuple(cols), values))
    except sqlite3.Error:
        pass
    return rowids, uniques


def _unique_values(record, cols):
    values = tuple(record['values'].get(c) for c in cols)
    return None if None in values else values


class _Live:
    """What the active database holds for one table, to classify its carved records."""

    def __init__(self, conns, table, identity):
        self.conn, self.table = conns[0], table
        self.rowids, self.uniques = _keys(conns[0], table)
        for other in conns[1:]:
            self.uniques += _keys(other, table)[1]
        info = conns[0].execute(f'PRAGMA table_info({_q(table)})').fetchall()
        pk = [r for r in info if r[5]]
        self.alias = pk[0][1] if len(pk) == 1 and (pk[0][2] or '').upper() == 'INTEGER' else None
        self.text = [r[1] for r in info if any(k in (r[2] or '').upper() for k in ('CHAR', 'CLOB', 'TEXT'))]
        self.required = {r[1]: r[4] is not None for r in info if r[3] and r[1] != self.alias}
        try:
            self.autoincrement = conns[0].execute('SELECT 1 FROM sqlite_sequence WHERE name = ?', (table,)).fetchone() is not None
        except sqlite3.Error:
            self.autoincrement = False
        self.identity = tuple(identity or ())
        self._idents = None

    def violates(self, record):
        """The NOT NULL column a record leaves NULL (or leaves out with no default), else None."""
        values = record['values']
        return next((c for c, default in self.required.items()
                     if (c in values and values[c] is None) or (c not in values and not default)), None)

    def _row(self, rowid, cols):
        return dict(zip(cols, self.conn.execute(f'SELECT {", ".join(map(_q, cols))} FROM {_q(self.table)} WHERE rowid = ?',
                                                (rowid,)).fetchone()))

    def _text_differs(self, record, rowid):
        cols = [c for c in self.text if c in record['values']]
        return bool(cols) and any(record['values'][c] != v for c, v in self._row(rowid, cols).items())

    def _match(self, values):
        """The row id of the one live row with these identity values, else None."""
        if self._idents is None:
            self._idents = collections.defaultdict(list)
            for r in self.conn.execute(f'SELECT rowid, {", ".join(map(_q, self.identity))} FROM {_q(self.table)}'):
                self._idents[tuple(r[1:])].append(r[0])
        rows = self._idents.get(values, [])
        return rows[0] if len(rows) == 1 else None

    def kind(self, record):
        """('reused' | 'earlier' | 'deleted' | None, live row id for an earlier version)."""
        rowid, values = record['rowid'], record['values']
        if rowid is not None and rowid in self.rowids:
            if self.identity and not self.autoincrement and any(
                    values.get(c) != v for c, v in self._row(rowid, list(self.identity)).items()):
                return 'reused', None
            return ('earlier', rowid) if self._text_differs(record, rowid) else (None, None)
        if rowid is None and self.identity:
            ident = tuple(values.get(c) for c in self.identity)
            match = None if None in ident else self._match(ident)
            if match is not None:
                return ('earlier', match) if self._text_differs(record, match) else (None, None)
        return 'deleted', None


def databases(files):
    """The SQLite files among files, each storage view of one file once, sidecars left out."""
    out, seen = [], set()
    for path in map(str, files):
        if path.endswith(_SIDECARS) or not is_sqlite(path) or _fingerprint(path) in seen:
            continue
        seen.add(_fingerprint(path))
        out.append(path)
    return out


def classify(path, others=(), identity=None):
    """The carved records of a database, classified (cached per path, others and identity):
    deleted {table: [record]}, earlier {table: [(record, live row id)]}, unattributed [record with
    reason and candidates], live {table: live row ids}, alias {table: rowid alias column},
    text {table: TEXT columns}. Every record kept carries its tier."""
    if path not in _CARVED:
        try:
            _CARVED[path] = (carve(path, unattributed=True), {})
        except Exception as ex:  # pylint: disable=broad-exception-caught
            logfunc(f'LEXIS carving: {os.path.basename(path)} could not be carved ({type(ex).__name__}: {ex})')
            _CARVED[path] = ([], {})
    records, cache = _CARVED[path]
    identity = identity or {}
    key = (tuple(others), tuple(sorted((t, tuple(c)) for t, c in identity.items())))
    if key not in cache:
        cache[key] = _classify(path, records, others, identity)
    return cache[key]


def _classify(path, records, others, identity):
    result = types.SimpleNamespace(deleted={}, earlier={}, unattributed=[], live={}, alias={}, text={})
    if not records:
        return result
    conns = [c for c in [_connect(path)] + [_connect(o) for o in others] if c]
    if not conns:
        return result
    for conn in conns:
        conn.text_factory = lambda b: b.decode('utf-8', 'replace')
    tables, out, earlier = {}, collections.defaultdict(dict), collections.defaultdict(dict)
    try:
        for record in records:
            name = record['table']
            if name is None:
                result.unattributed.append(dict(record, tier='freelist', reason='freelist page: fits more than one table'))
                continue
            if name not in tables:
                tables[name] = _Live(conns, name, identity.get(name))
            live = tables[name]
            if live.rowids is None:
                # the active table could not be read: never called deleted, only listed with the reason
                result.unattributed.append(dict(record, tier=tier(record), candidates=[name],
                                                reason='the table could not be read in the active database: not compared'))
                continue
            if any(_unique_values(record, cols) in values for cols, values in live.uniques):
                # the same record is in the active database (or another one given): only an older text of it is kept
                kind, rowid = (None, None) if record['attributed'] == 'shape' else live.kind(record)
                if kind == 'earlier':
                    earlier[name].setdefault((rowid, tuple(record['values'].items())), (dict(record, tier=tier(record)), rowid))
                continue
            column = live.violates(record)
            if column:
                result.unattributed.append(dict(record, tier=tier(record), candidates=[name],
                                                reason=f'NULL in the NOT NULL column {column}'))
                continue
            if record['attributed'] == 'shape':
                kind, rowid, record = 'deleted', None, dict(record, tier='freelist')
            else:
                kind, rowid = live.kind(record)
                record = dict(record, tier='reused' if kind == 'reused' else tier(record))
            if kind == 'earlier':
                earlier[name].setdefault((rowid, tuple(record['values'].items())), (record, rowid))
            elif kind:
                ident = record['rowid'] if record['rowid'] is not None else id(record)
                previous = out[name].get(ident)
                if previous is None or _RANK[tier(record)] <= _RANK[tier(previous)]:
                    out[name][ident] = record  # the best found, the newest version among equals
    finally:
        for conn in conns:
            conn.close()
    for name, live in tables.items():
        if live.rowids is None:
            logfunc(f'LEXIS carving: {os.path.basename(path)}: table {name} could not be read; its records not compared')
            continue
        result.live[name], result.alias[name], result.text[name] = live.rowids, live.alias, live.text
    result.earlier = {name: list(found.values()) for name, found in earlier.items()}
    for name, found in out.items():
        # A record without its row id that shares a UNIQUE key with a better one is the same record.
        cols_list = [cols for cols, _ in tables[name].uniques]
        seen, kept = set(), []
        for record in sorted(found.values(), key=lambda r: _RANK[tier(r)]):
            idents = {(cols, _unique_values(record, cols)) for cols in cols_list} - {(cols, None) for cols in cols_list}
            if idents & seen:
                continue
            seen |= idents
            kept.append(record)
        result.deleted[name] = kept
    return result


def _fingerprint(path):
    """Size and the hash of the first and last 64 KiB: the storage views of one file are read once."""
    try:
        size = os.path.getsize(path)
        with open(path, 'rb') as handle:
            head = handle.read(65536)
            handle.seek(max(0, size - 65536))
            return size, hashlib.sha1(head + handle.read()).hexdigest()
    except OSError:
        return path


def _cell(value):
    return value if isinstance(value, (str, int, float, bytes, type(None))) else repr(value)


def _row_key(row):
    return tuple(_cell(v) for v in row)


def _fills(row, old):
    """row is old with some of its empty cells filled."""
    return len(row) == len(old) and row != old and all(o == n or o in (None, '') for o, n in zip(old, row))


def _added(before, rows, strict=True):
    """Counter of the rows added to `before`. A row that fills the empty cells of a row that went
    is not added. None (strict) when a row of `before` changed any other way."""
    after = collections.Counter(_row_key(r) for r in rows)
    new, gone = after - before, before - after
    for old in gone.elements():
        # ponytail: quadratic in the rows that changed; a lookup table changes few
        fill = next((k for k in new if new[k] > 0 and _fills(k, old)), None)
        if fill is not None:
            new[fill] -= 1
        elif strict:
            return None
    return +new


class Files:
    """The run's context with files_found replaced by the given files."""

    def __init__(self, context, files):
        self._context, self._files = context, files

    def get_files_found(self):
        return self._files

    def __getattr__(self, name):
        return getattr(self._context, name)


def header_names(headers):
    """The column names of an artifact's headers, a typed header ('X', 'datetime') giving X."""
    return [h[0] if isinstance(h, tuple) else h for h in headers]


class Found(tuple):
    """(row, tier, database path), unpacked as before; tables: the (table, tier) whose carved
    records the row needs; status: 'Deleted' or 'Chat deleted' (a live message, its chat carved)."""

    def __new__(cls, row, level, path, tables=(), status='Deleted'):
        self = super().__new__(cls, (row, level, path))
        self.tables, self.status = tuple(tables), status
        return self

    def with_row(self, row):
        return Found(row, self[1], self[2], self.tables, self.status)


class Result(tuple):
    """(rows, sources), unpacked as before, with chats (the deleted records of the chat tables),
    unattributed (records no table can claim) and edits {live row key: [[(cell, earlier text)]]}."""

    def __new__(cls, rows, sources):
        self = super().__new__(cls, (rows, sources))
        self.chats, self.unattributed, self.edits = [], [], {}
        return self


class _Reads:
    """Records the tables read through every SQLite connection opened on one file while active."""

    def __init__(self, path):
        self.path, self.tables, self._connect = os.path.normcase(os.path.abspath(path)), set(), sqlite3.connect

    def __enter__(self):
        def connect(database, *args, **kwargs):
            conn = self._connect(database, *args, **kwargs)
            target = str(database)
            if target.startswith('file:'):
                target = unquote(target[5:].split('?', 1)[0])  # ilapfuncs percent-encodes the whole path
            if os.path.normcase(os.path.basename(target.replace('\\', '/'))) == os.path.basename(self.path):
                conn.set_authorizer(self._authorize)
            return conn
        sqlite3.connect = connect
        return self

    def _authorize(self, action, arg1, *_):
        if action == sqlite3.SQLITE_READ and arg1:
            self.tables.add(arg1)
        return sqlite3.SQLITE_OK

    def __exit__(self, *_):
        sqlite3.connect = self._connect


def _call(run, swap, path, work, rel, quiet=False):
    """run on the file list with the working copy; its path in the rows put back to the database's."""
    try:
        _, rows, _ = run(swap)
    except Exception as ex:  # pylint: disable=broad-exception-caught
        if not quiet:
            logfunc(f'LEXIS carving: {os.path.basename(path)}: {type(ex).__name__}: {ex}')
        return None
    forms = {work, work.replace('\\', '/')}
    mapped = []
    for row in rows:
        cells = []
        for cell in row:
            if isinstance(cell, str):
                for form in forms:
                    cell = cell.replace(form, rel)
            cells.append(cell)
        mapped.append(tuple(cells))
    return mapped


def _copy(path, context):
    """A private copy of the database, at its relative path under the temporary folder."""
    rel = context.get_relative_path(path) if hasattr(context, 'get_relative_path') else path
    parts = [p for p in os.path.splitdrive(rel)[1].replace('\\', '/').split('/') if p]
    work = os.path.join(tempfile.mkdtemp(dir=temp()), *parts)
    os.makedirs(os.path.dirname(work), exist_ok=True)
    source = _connect(path)
    if source is None:
        return None, rel
    target = sqlite3.connect(work)
    source.backup(target)
    source.close()
    target.execute('PRAGMA journal_mode=DELETE')  # the copy has no log: read as a plain file, nothing logged
    for (name,) in target.execute("SELECT name FROM sqlite_master WHERE type = 'trigger'").fetchall():
        target.execute(f'DROP TRIGGER {_q(name)}')
    target.commit()
    target.close()
    return work, rel


def _assign(records, live):
    """{id(record): row id it is written under}: its own when free, otherwise a negative one, which
    SQLite never gives a row (so a join on the row id never attaches another row's data)."""
    taken, out = set(live), {}
    for record in records:
        if record['rowid'] is not None and tier(record) != 'reused' and record['rowid'] not in taken:
            out[id(record)] = record['rowid']
            taken.add(record['rowid'])
    fresh = min(taken | {0}) - 1
    for record in records:
        if id(record) not in out:
            out[id(record)], fresh = fresh, fresh - 1
    return out


class _Database:
    """The passes over one database for one artifact."""

    def __init__(self, path, found, call, reads, state):
        self.path, self.call, self.reads = path, call, reads
        # a copy: the records the artifact fails on leave deleted for unattributed in this artifact only
        # (classify() caches found for the other artifacts reading the database)
        self.found = types.SimpleNamespace(**dict(vars(found), deleted={t: list(r) for t, r in found.deleted.items()},
                                                  unattributed=list(found.unattributed)))
        self.live, self.seen, self.chat_tables, self.work = state['live'], state['seen'], state['chat_tables'], state['work']
        self.rowids = {t: _assign(r, found.live.get(t, ())) for t, r in found.deleted.items()}

    def put(self, table, records, empty=False):
        """The table's carved records in the copy: all its rows replaced (empty) or the ones written before."""
        conn = sqlite3.connect(self.work)
        conn.execute('PRAGMA ignore_check_constraints = 1')
        if empty:
            conn.execute(f'DELETE FROM {_q(table)}')
        else:
            conn.executemany(f'DELETE FROM {_q(table)} WHERE rowid = ?', [(i,) for i in self.rowids[table].values()])
        alias = self.found.alias.get(table)
        for record in sorted(records, key=lambda r: r['rowid'] is None):  # row ids first, row-id-less last
            cols = [c for c in record['values'] if c != alias]
            conn.execute(f'INSERT OR IGNORE INTO {_q(table)} (rowid{"".join(", " + _q(c) for c in cols)}) '
                         f'VALUES ({", ".join("?" * (len(cols) + 1))})',
                         [self.rowids[table][id(record)]] + [record['values'][c] for c in cols])
        conn.commit()
        conn.close()

    def restore(self, table):
        """Put back a table's live rows in the working copy, so the next table is tried against them."""
        source = _connect(self.path)
        if source is None:
            return
        conn = sqlite3.connect(self.work)
        cols = [c[1] for c in conn.execute(f'PRAGMA table_info({_q(table)})')]
        names = ', '.join(map(_q, cols))
        conn.execute(f'DELETE FROM {_q(table)}')
        rows = source.execute(f'SELECT rowid, {names} FROM {_q(table)}')
        conn.executemany(f'INSERT OR IGNORE INTO {_q(table)} (rowid, {names}) VALUES ({", ".join("?" * (len(cols) + 1))})', rows)
        conn.commit()
        conn.close()
        source.close()

    def status(self, tables):
        return 'Chat deleted' if tables and all(t in self.chat_tables for t, _ in tables) else 'Deleted'

    def per_table(self):
        """Each table's records alone, tier by tier: the rows they add. Returns (rows, tables tried)."""
        rows, tried = [], []
        for table in sorted(set(self.found.deleted) & self.reads):
            self.put(table, [], empty=True)
            empty = self.call()
            lookup = empty is None
            baseline = collections.Counter(_row_key(r) for r in empty or ())
            for level in TIERS:
                group = [r for r in self.found.deleted[table] if tier(r) == level]
                if lookup or not group:
                    continue
                self.put(table, group, empty=True)
                got = self.call()
                if got is None:   # the artifact fails on some records: the others are still read
                    group = self._without_failing(table, level, group)
                    if not group:
                        continue
                    self.put(table, group, empty=True)
                    got = self.call()
                new = None if got is None else _added(baseline, got)
                if new is None:
                    if got is not None:
                        logfunc(f'LEXIS carving: {os.path.basename(self.path)}, table {table}: its records change rows '
                                'the artifact already returns, so it is not read as deleted messages')
                    lookup = True
                    continue
                for row in got:
                    key = _row_key(row)
                    if new[key] > 0:
                        new[key] -= 1
                        if key not in self.seen:
                            self.seen.add(key)
                            rows.append(Found(row, level, self.path, ((table, level),), self.status(((table, level),))))
            self.restore(table)
            if not lookup:
                tried.append(table)
        return rows, tried

    def _without_failing(self, table, level, group):
        """The group without the records the artifact fails on, found by halving it; those become
        unattributed records of the table, with the reason, instead of costing the others."""
        bad, unsure, runs = ([], [], 0) if len(group) > 1 else (list(group), [], 0)
        parts = [group[:len(group) // 2], group[len(group) // 2:]] if len(group) > 1 else []
        while parts:
            part = parts.pop()
            if runs >= _SPLIT_RUNS:
                unsure += part
                continue
            self.put(table, part, empty=True)
            runs += 1
            if self.call(quiet=True) is not None:
                continue
            if len(part) == 1:
                bad += part
            else:
                parts += [part[:len(part) // 2], part[len(part) // 2:]]
        out = {id(r) for r in bad + unsure}
        if not out:
            return group   # every half reads: the records fail only together
        self.found.deleted[table] = [r for r in self.found.deleted[table] if id(r) not in out]
        self.found.unattributed += [dict(r, candidates=[table], reason='the artifact fails reading this record as a row '
                                         f'of {table}') for r in bad]
        self.found.unattributed += [dict(r, candidates=[table], reason='the artifact fails reading a group of records '
                                         f'of {table} holding this one; not tried alone') for r in unsure]
        logfunc(f'LEXIS carving: {os.path.basename(self.path)}, table {table}: the artifact fails on {len(bad)} of '
                f'{len(group)} {level} records{f" ({len(unsure)} more not tried alone)" if unsure else ""}; '
                'listed as unattributed, the others read')
        return [r for r in group if id(r) not in out]

    def _drops(self, table, keep, full, keys):
        """The keys whose count falls when only `keep` of the table's records are in the copy."""
        self.put(table, keep)
        got = self.call()
        self.put(table, self.found.deleted[table])
        if got is None:
            return set()
        counts = collections.Counter(_row_key(r) for r in got)
        return {k for k in keys if counts[k] < full[k]}

    def joint(self, rows, tried):
        """All tried tables' records together; new rows attributed by leaving one group out."""
        tables = [t for t in tried if self.found.deleted.get(t)]
        if len(tables) < 2 and not set(tables) & set(self.chat_tables):
            return rows, None
        for table in tables:
            self.put(table, self.found.deleted[table])
        got = self.call()
        if got is None:
            for table in tables:
                self.put(table, [])
            return rows, None
        full = collections.Counter(_row_key(r) for r in got)
        new = _added(self.live, got, strict=False)
        mine = {_row_key(f[0]): i for i, f in enumerate(rows)}
        targets = []
        for row in got:
            key = _row_key(row)
            if new[key] <= 0:
                continue
            new[key] -= 1
            if key in self.seen:
                continue
            self.seen.add(key)
            targets.append((key, row, next((i for k, i in mine.items() if _fills(key, k)), None)))
        keys = {t[0] for t in targets}
        decisive = collections.defaultdict(list)
        for table in tables if keys else ():
            for key in (self._drops(table, [], full, keys) if len(tables) > 1 else keys):
                decisive[key].append(table)
        levels = {}
        for table in {t for ts in decisive.values() for t in ts}:
            present = sorted({tier(r) for r in self.found.deleted[table]}, key=_RANK.get)
            for level in present:
                hit = keys if len(present) == 1 else self._drops(
                    table, [r for r in self.found.deleted[table] if tier(r) != level], full, keys)
                for key in hit:
                    levels.setdefault((key, table), level)
            for key in keys:
                levels.setdefault((key, table), present[0])
        for key, row, old in targets:
            used = tuple((t, levels[(key, t)]) for t in decisive[key]) or tuple(
                (t, min((tier(r) for r in self.found.deleted[t]), key=_RANK.get)) for t in tables)
            level = max((lv for _, lv in used), key=_RANK.get)
            found = Found(row, level, self.path, used, self.status(used))
            if old is None:
                rows.append(found)
            else:
                rows[old] = found
        return rows, full

    def chats(self, rows, full):
        """The deleted records of the chat tables, each with the rows it is needed for."""
        out = []
        keys = {_row_key(f[0]) for f in rows}
        for table in sorted(set(self.chat_tables) & set(self.found.deleted)):
            records = self.found.deleted[table]
            count = full is not None and table in self.reads and len(records) <= _CHAT_RECORDS
            for record in records:
                messages = len(self._drops(table, [r for r in records if r is not record], full, keys)) if count else None
                out.append({'path': self.path, 'table': table, 'record': record, 'tier': tier(record), 'messages': messages})
        if full is not None:
            for table in set(self.found.deleted) & self.reads:
                self.put(table, [])
        return out

    def edits(self, tables, live_rows, identity):
        """Earlier texts of live rows, placed with one run where a marker before each edited cell
        names its row and column. Identity columns are never marked: they name the row, and a marker
        there changes which rows the artifact's query returns."""
        marks, conn = {}, sqlite3.connect(self.work)
        conn.text_factory = lambda b: b.decode('utf-8', 'replace')
        for table in sorted(set(tables) & set(self.found.earlier) & self.reads):
            for record, rowid in self.found.earlier[table]:
                if tier(record) in ('freelist', 'reused'):
                    continue
                for col in [c for c in self.found.text.get(table, ()) if c not in identity.get(table, ())]:
                    old = record['values'].get(col)
                    now = conn.execute(f'SELECT {_q(col)} FROM {_q(table)} WHERE rowid = ?', (rowid,)).fetchone()
                    if isinstance(old, str) and now and isinstance(now[0], str) and old != now[0]:
                        marks.setdefault((table, rowid, col), []).append((record, old))
        conn.close()
        if not marks:
            return {}
        names = list(marks)
        conn = sqlite3.connect(self.work)
        for n, (table, rowid, col) in enumerate(names):
            conn.execute(f'UPDATE {_q(table)} SET {_q(col)} = ? || {_q(col)} WHERE rowid = ?', (f'⁣{n}⁣', rowid))
        conn.commit()
        conn.close()
        got = self.call()
        for table in {t for t, _, _ in names}:
            self.restore(table)
        db = os.path.basename(self.path)
        if got is None or len(got) != len(live_rows):
            logfunc(f'LEXIS carving: {db}: earlier texts not placed (the marked run returned other rows)')
            return {}
        out, placed = {}, set()
        for row in got:
            cells = [(i, [int(m) for m in _MARK.findall(c)]) for i, c in enumerate(row) if isinstance(c, str)]
            if not any(m for _, m in cells):
                continue
            key = _row_key(_MARK.sub('', c) if isinstance(c, str) else c for c in row)
            if key not in self.live:
                continue  # the cell changed beyond the marker: not placed
            versions = out.setdefault(key, {})
            for i, found in cells:
                for n in found:
                    placed.add(n)
                    for record, old in marks[names[n]]:
                        versions.setdefault(id(record), (record, []))[1].append((i, old))
        logfunc(f'LEXIS carving: {db}: {len(placed)} earlier texts placed, {len(names) - len(placed)} not placed')
        return {key: sorted(v.values(), key=lambda version: position(version[0])) for key, v in out.items()}


def recovered(run, files, live_rows, context, others=(), identity=None, chat_tables=(), edit_tables=None, name=''):
    """Rows the deleted records of the SQLite files among `files` add to the output of `run`.

    run: called with a file list, returns the standard function's (headers, rows, source).
    live_rows: the rows run(files) returned. others: databases whose UNIQUE keys also count as
    present (decrypted backups). identity: {table: columns} telling a reused row id from an edit.
    chat_tables: the tables of chats. edit_tables: the tables whose earlier versions are edits of
    the row (default: the tables of identity). Returns a Result: ([Found], source paths that gave
    rows), with .chats, .unattributed and .edits.
    """
    files = [str(f) for f in files]
    live = collections.Counter(_row_key(r) for r in live_rows)
    result, read, runs, started = Result([], []), set(), [0], time.monotonic()
    edit_tables = set(identity or ()) if edit_tables is None else set(edit_tables)
    for path in files:
        if path.endswith(_SIDECARS) or not is_sqlite(path) or _fingerprint(path) in read:
            continue
        read.add(_fingerprint(path))
        found = classify(path, others, identity)
        if not (found.deleted or found.earlier or found.unattributed):
            continue
        work, rel = _copy(path, context)
        if work is None:
            continue
        swap = [work if f == path else f for f in files if f not in (path + s for s in _SIDECARS)]

        def call(swap=swap, path=path, work=work, rel=rel, quiet=False):
            runs[0] += 1
            return _call(run, swap, path, work, rel, quiet)

        with _Reads(work) as reads:
            if call() is None:
                continue
        db = _Database(path, found, call, reads.tables,
                       {'live': live, 'seen': set(live) | {_row_key(f[0]) for f in result[0]},
                        'chat_tables': tuple(chat_tables), 'work': work})
        rows, tried = db.per_table()
        rows, full = db.joint(rows, tried)
        result.chats += db.chats(rows, full)
        result.edits.update(db.edits(edit_tables, live_rows, identity or {}))
        result.unattributed += [dict(r, path=path) for r in db.found.unattributed
                                if set(r.get('candidates') or ()) & reads.tables]
        result[0].extend(rows)
        if rows:
            result[1].append(path)
    if result[0] or result.chats or result.unattributed:
        logfunc(f'LEXIS carving{" " + name if name else ""}: {len(result[0])} rows, {len(result.chats)} chat records, '
                f'{len(result.unattributed)} unattributed records; {runs[0]} runs in {time.monotonic() - started:.1f} s')
    return result


def recovered_safe(run, files, live_rows, context, **options):
    """recovered(), or no rows with the error logged: a carving that fails never costs the artifact its own rows."""
    try:
        return recovered(run, files, live_rows, context, **options)
    except Exception as ex:  # pylint: disable=broad-exception-caught
        logfunc(f"LEXIS carving: {options.get('name', '')}: {ex}")
        return Result([], [])


def with_carving(run, context, name, files=None, **options):
    """run(context) -> (headers, rows, source), with RECOVERY appended and the rows the deleted records of its SQLite
    files add (recovered_safe, marked). files: the stores run reads, default the context's; carving swaps one at a time
    for its copy, so run has to pick the copy in its place."""
    headers, rows, source = run(context)
    files = [str(f) for f in (context.get_files_found() if files is None else files)]
    result = recovered_safe(lambda fs: run(Files(context, fs)), files, rows, context, name=name, **options)
    headers, rows = marked(headers, rows, result[0], result.edits)
    return headers, rows, '\n'.join(dict.fromkeys(s for s in str(source or '').split('\n') + list(result[1]) if s))


def note(level, path, tables=(), status='Deleted'):
    """The Recovered text of a row: the database, and every table it needs with its reliability."""
    db = os.path.basename(path)
    if status == 'Chat deleted':
        return f'Message in the active database; its chat carved from {db}, ' + ', '.join(
            f'table {t} ({TIERS[lv]})' for t, lv in tables)
    if len(tables) > 1:
        return f'Deleted: carved from {db}; ' + '; '.join(f'table {t}, reliability {TIERS[lv]}' for t, lv in tables)
    if tables:
        return f'Deleted: carved from {db}, table {tables[0][0]}; reliability {TIERS[level]}'
    return f'Deleted: carved from {db}; reliability {TIERS[level]}'


def chat_state(tables, chat_tables, row_chat_empty):
    """Chat In Active Database of a row: No when a chat table's carved record is needed for it."""
    if any(t in chat_tables for t, _ in tables):
        return 'No'
    return '' if row_chat_empty else 'Yes'


def position(record):
    """Storage order of a record: stale WAL frames, main file, current WAL frames, free space."""
    origin = record['origin']
    rank = 3 if record['kind'] == 'free space' else 0 if 'before last checkpoint' in origin else (
        1 if origin.startswith('main') else 2)
    frame = re.match(r'WAL frame (\d+)', origin)
    return rank, int(frame.group(1)) if frame else 0, record['page'] or 0, record['offset'] or 0


def history(names, versions):
    """Edit History text (spec §1): one line per earlier version [(record, [(cell index, value)])],
    'Earlier <column> (<origin>, reliability <tier>): <value as stored>', in storage order, never a
    chronology. A value on several lines is written on one, its lines joined by spaces."""
    lines = []
    for record, cells in versions:
        where = f"{record['origin']} page {record['page']}, {record['kind']}, reliability {TIERS[tier(record)]}"
        values = [(names[i], ' '.join(str(v).splitlines())) for i, v in cells]
        if len(values) == 1:
            lines.append(f'Earlier {values[0][0]} ({where}): {values[0][1]}')
        else:
            lines.append(f"Earlier {', '.join(n for n, _ in values)} ({where}): "
                         + ' · '.join(f'{n}: {v}' for n, v in values))
    return '\n'.join(lines)


ORIGIN = ('Record Origin', 'Recovery Method', 'Recovery Location')


def with_origin(headers, rows, found):
    """recovered()'s rows for an artifact that reads the write-ahead log itself (a Record Origin
    column): a carved row equal, origin columns aside, to one of the artifact's rows is left out,
    and the others get Record Origin Recovered and Recovery Method LEXIS carving."""
    names = header_names(headers)
    if 'Record Origin' not in names:
        return found
    skip = {i for i, n in enumerate(names) if n in ORIGIN}

    def key(row):
        return _row_key(v for i, v in enumerate(row[:len(names)]) if i not in skip)

    known = {key(r) for r in rows}
    out = []
    for item in found:
        row = item[0]
        if key(row) in known:
            continue
        row = list(row)
        row[names.index('Record Origin')] = 'Recovered'
        if 'Recovery Method' in names:
            row[names.index('Recovery Method')] = 'LEXIS carving'
        out.append(item.with_row(tuple(row)) if isinstance(item, Found) else (tuple(row),) + tuple(item[1:]))
    return out


RECOVERY = ('Recovered', 'Record Status', 'Recovered Via', 'Chat In Active Database', 'Edit History')


def marked(headers, rows, found, edits, chat_tables=(), chat_cells=()):
    """headers + RECOVERY, and the rows: the live rows with their Edit History, then the rows of
    found. Chat In Active Database only where the caller names the chat cells of a row."""
    names = header_names(headers)
    cells = [names.index(c) for c in chat_cells if c in names]
    out = []
    for row in rows:
        versions = edits.get(_row_key(row))
        out.append(tuple(row) + ('', '', '', '', history(names, versions) if versions else ''))
    for item in found:
        row, level, path = item[0], item[1], item[2]
        tables, status = getattr(item, 'tables', ()), getattr(item, 'status', 'Deleted')
        state = chat_state(tables, chat_tables, all(row[i] in (None, '') for i in cells)) if cells else ''
        out.append(tuple(row) + (note(level, path, tables, status), status, 'carving', state, ''))
    return tuple(headers) + RECOVERY, out


def _origin(record):
    return f"{record['origin']}, {record['kind']}"


UNATTRIBUTED = ('Database', 'Table Candidates', 'Reason', 'Origin', 'Page', 'Offset', 'Row ID', 'Values As Stored',
                'Reliability')


def unattributed(path, records):
    """Rows of the records no single table of the database can claim (UNATTRIBUTED); path is the
    database's path inside the extraction, which names the app the records belong to."""
    rows = []
    for r in records:
        values = r['values'].items() if isinstance(r['values'], dict) else enumerate(r['values'])
        rows.append((path, ', '.join(r.get('candidates') or ()), r['reason'], _origin(r), r['page'],
                     r['offset'], r['rowid'], '; '.join(f'{k}: {v!r}' for k, v in values),
                     _AMBIGUOUS if r.get('table') is None else TIERS[tier(r)]))
    return rows


CHATS = ('Chat Key', 'Subject', 'Reliability', 'Row ID', 'Origin', 'Page', 'Offset', 'Messages Recovered With It',
         'Database')


def chat_rows(chats, columns):
    """Rows of the deleted chat records (CHATS); columns: {chat table: (key column, subject column)}."""
    rows = []
    for c in chats:
        record, (key, subject) = c['record'], columns.get(c['table'], (None, None))
        values = record['values']
        rows.append((values.get(key), values.get(subject), TIERS[c['tier']], record['rowid'], _origin(record),
                     record['page'], record['offset'], c['messages'], os.path.basename(c['path'])))
    return rows
_REV = 'b93cc8b843be57535161'
