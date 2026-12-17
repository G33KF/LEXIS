# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: an artifact that is one query over one SQLite database of an app, read once per Android user
(storagePathViews), each row through a converter, with the deleted records carved (lexis_carving.with_carving).

This module has no ``__artifacts_v2__`` block, so the plugin loader skips it as an artifact."""
import fnmatch
import json
import math
import os
import re
import sqlite3
import types
from datetime import datetime, timedelta, timezone

from scripts.artifacts.storagePathViews import unique_files
from scripts.ilapfuncs import artifact_processor, convert_unix_ts_to_utc, logfunc, open_sqlite_db_readonly
from scripts.lexis_artifacts.lexis_common import HERE, load

carving = load(HERE / 'lexis_carving.py', 'lexis_carving_helper_tables')


def utc(value, scale=1000):
    """value / scale as UTC; scale None: the unit taken from the magnitude. '' for empty, zero, negative (apps store
    -1 for 'never') or unreadable."""
    try:
        if not value or int(value) <= 0:
            return ''
        return convert_unix_ts_to_utc(int(value) / scale if scale else int(value))
    except (TypeError, ValueError, OverflowError, OSError):
        return ''


_EPOCH = datetime(1970, 1, 1, tzinfo=timezone.utc)


def exact(value, scale=1000):
    """value / scale as UTC with its sub-second part, which utc cuts; '' for empty, zero, negative or unreadable. The
    fraction shows in the HTML and TSV reports: the LAVA database keeps whole seconds."""
    try:
        return _EPOCH + timedelta(microseconds=int(value) * 1_000_000 // scale) if value and int(value) > 0 else ''
    except (TypeError, ValueError, OverflowError):
        return ''


def blank(value):
    return '' if value is None else value


_ISO = re.compile(r'(\d{4})-(\d\d)-(\d\d)[T ](\d\d):(\d\d):(\d\d)(?:\.(\d+))?')


def iso_utc(text):
    """An ISO 8601 date and time read as UTC, fractions beyond microseconds cut; '' when the text is not one. A zone
    suffix is not applied: use it for values that end in Z or are known to be UTC."""
    match = _ISO.match(str(text or ''))
    if not match:
        return ''
    try:
        return datetime(*map(int, match.groups()[:6]), int((match.group(7) or '0')[:6].ljust(6, '0')), timezone.utc)
    except ValueError:
        return ''


def json_of(value, kind=dict):
    """The JSON object (kind=list: array) of a text or UTF-8 blob column; an empty one when absent or not that."""
    try:
        found = json.loads(value.decode('utf-8') if isinstance(value, bytes) else value)
    except (ValueError, AttributeError, TypeError):
        return kind()
    return found if isinstance(found, kind) else kind()


def _no_position(value):
    try:
        number = float(value or 0)
    except (TypeError, ValueError):
        return False
    return number == 0 or math.isnan(number)


def place(lat, lon):
    """Coordinates as stored, empty when neither is a position: NULL, 0 or NaN (a DEFAULT NAN is stored as text)."""
    return ('', '') if _no_position(lat) and _no_position(lon) else (blank(lat), blank(lon))


def columns(db, table, wanted):
    """wanted as a SELECT list over table: each name the table has, NULL for one it lacks (an older version)."""
    have = {row[1] for row in db.execute(f'PRAGMA table_info("{table}")')}
    return ', '.join(name if name in have else 'NULL' for name in wanted)


def stores(context, name):
    """The files named name (or any of a tuple of names; a name may be an fnmatch pattern, for a store named after
    its account), one per Android user: the same file under /data/data and /data/user/0 is one."""
    names = (name,) if isinstance(name, str) else tuple(name)
    return [str(f) for f in unique_files(context)
            if any(fnmatch.fnmatchcase(os.path.basename(str(f)), n) for n in names)]


def table_artifact(namespace, key, database, headers, query, convert, label):
    """Defines namespace[key]: query over each Android user's database, each row through convert(context, row), a
    Source File column appended, deleted records carved. label names the app in the log. query may be a function of
    the open database returning the SQL, for a schema that differs between versions."""
    def run(context):
        rows, sources = [], []
        for path in stores(context, database):
            db = open_sqlite_db_readonly(path)
            if db is None:
                continue
            try:
                found = db.execute(query(db) if callable(query) else query).fetchall()
            except sqlite3.Error as ex:
                logfunc(f'{label}: {context.get_relative_path(path)}: {ex}')
                continue
            finally:
                db.close()
            sources.append(path)
            rows += [tuple(convert(context, r)) + (context.get_relative_path(path),) for r in found]
        return tuple(headers) + ('Source File',), rows, '\n'.join(sources)

    with_carving, find = carving.with_carving, stores

    def artifact(context):
        # only the stores run reads: carving swaps one for its copy, which run then picks in its place
        return with_carving(run, context, key, find(context, database))
    # artifact_processor reads the artifact's entry from func.__globals__ and the file from its code: the LEXIS
    # module's, so the body uses free variables only
    func = types.FunctionType(artifact.__code__.replace(co_name=key, co_filename=namespace['__file__']), namespace,
                              key, None, artifact.__closure__)
    func.__qualname__, func.__module__ = key, namespace['__name__']
    namespace[key] = artifact_processor(func)
_REV = 'be80893ab1676d4263b7'
