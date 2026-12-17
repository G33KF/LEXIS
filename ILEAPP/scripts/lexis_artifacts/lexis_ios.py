# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""Helpers shared by the LEXIS modules for iOS system stores: a guarded read-only query, and the few
NSKeyedArchiver and plist values those stores keep in blobs, read without interpreting them."""
import json
import plistlib
import sqlite3
from datetime import datetime, timedelta, timezone
from urllib.parse import urljoin
from xml.parsers.expat import ExpatError

from scripts.ilapfuncs import logfunc, open_sqlite_db_readonly

# ExpatError: a malformed XML plist; RecursionError: a binary plist nested too deep
PLIST_ERRORS = (ValueError, TypeError, IndexError, KeyError, OverflowError, ExpatError, RecursionError)
MAC_EPOCH = datetime(2001, 1, 1, tzinfo=timezone.utc)


def query(path, table, sql, params=()):
    """Rows of sql on the SQLite file at path; [] with a log line when table is absent or the query fails."""
    db = open_sqlite_db_readonly(path)
    if not db:
        return []
    try:
        if not db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name=?", (table,)).fetchone():
            logfunc(f'{table} is absent in {path}')
            return []
        return db.execute(sql, params).fetchall()
    except sqlite3.Error as ex:
        logfunc(f'{table} in {path}: {ex}')
        return []
    finally:
        db.close()


def plist(blob):
    """The plist in blob, or None when blob is empty or not a plist."""
    if not blob:
        return None
    try:
        return plistlib.loads(bytes(blob))
    except PLIST_ERRORS:
        return None


def plist_text(blob):
    """A plist blob as compact JSON text (bytes as hex); the raw hex when it is not a plist."""
    value = plist(blob)
    if value is None:
        return bytes(blob).hex() if blob else ''
    return json.dumps(value, default=lambda v: v.hex() if isinstance(v, bytes) else str(v), sort_keys=True)


def _deref(objects, value):
    if isinstance(value, plistlib.UID):
        value = objects[value.data] if value.data < len(objects) else None
    return None if value == '$null' else value


def nska_url(blob):
    """The first NSURL archived in blob, joined to its base when one is recorded; '' when there is none."""
    value = plist(blob)
    objects = value.get('$objects', []) if isinstance(value, dict) else []
    for obj in objects:
        if isinstance(obj, dict) and 'NS.relative' in obj:
            relative = _deref(objects, obj['NS.relative'])
            base = _deref(objects, obj.get('NS.base'))
            if isinstance(base, dict):  # the base is an NSURL of its own
                base = _deref(objects, base.get('NS.relative'))
            if isinstance(relative, str):
                return urljoin(base, relative) if isinstance(base, str) else relative
    return ''


def _decode(objects, value, depth):
    value = _deref(objects, value)
    if depth > 12 or not isinstance(value, dict):
        return value
    if 'NS.time' in value:
        try:
            return MAC_EPOCH + timedelta(seconds=value['NS.time'])
        except PLIST_ERRORS:
            return None
    if 'NS.string' in value:
        return _decode(objects, value['NS.string'], depth + 1)
    for key in ('NS.bytes', 'NS.data'):
        if key in value:
            return _decode(objects, value[key], depth + 1)
    if 'NS.objects' in value:
        items = [_decode(objects, item, depth + 1) for item in value['NS.objects']]
        if 'NS.keys' in value:
            keys = (_decode(objects, k, depth + 1) for k in value['NS.keys'])
            return dict(zip((k if isinstance(k, (str, int, float)) else str(k) for k in keys), items))
        return items
    return {k: _decode(objects, v, depth + 1) for k, v in value.items() if not k.startswith('$')}


def nska_root(blob):
    """The root object archived in blob as plain values: NSDate as an aware UTC datetime, strings, data, lists and
    dicts (an archived object becomes a dict of its keys); None when blob is not an NSKeyedArchiver plist."""
    value = plist(blob)
    if not isinstance(value, dict) or '$objects' not in value:
        return None
    top = value.get('$top')
    return _decode(value['$objects'], top.get('root') if isinstance(top, dict) else None, 0)


def nska_values(blob, key):
    """Every value archived under key in blob, in archive order; [] when there is none."""
    value = plist(blob)
    objects = value.get('$objects', []) if isinstance(value, dict) else []
    return [_decode(objects, obj[key], 0) for obj in objects if isinstance(obj, dict) and key in obj]


def nska_error(blob):
    """'domain code' of the first NSError archived in blob; '' when there is none."""
    value = plist(blob)
    objects = value.get('$objects', []) if isinstance(value, dict) else []
    for obj in objects:
        if isinstance(obj, dict) and 'NSCode' in obj:
            return f"{_deref(objects, obj.get('NSDomain')) or ''} {obj['NSCode']}".strip()
    return ''
_REV = 'a5801d73ef4c46cd8d21'
