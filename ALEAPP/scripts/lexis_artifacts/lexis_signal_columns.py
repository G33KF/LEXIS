# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: the columns Signal - Messages gets from patches/signalAndroid.diff (edit history), read from a decrypted
signal.db. Not a plugin. The proposal module already reports the revision chain (Revision Number, Latest Revision ID,
Original Message ID), the story type, the parent story, the reactions, Deleted By, Mentions and Mentions Me."""
from scripts.ilapfuncs import logfunc

EXTRA_HEADERS = ('Record Status', 'Edited At', 'Edit History')
SOURCE = ('Columns and tables from Signal-Android MessageTable.kt and MentionTable.kt at commit '
          'ad141bb6af88ef67aea05d3d0e55cf9760fe56eb (format only): an edit inserts a new message row and the '
          'earlier revisions point to it through latest_revision_id, original_message_id names the first one '
          'and revision_number the order; story_type above 0 is a story and parent_story_id the story a reply '
          'answers. Verified on synthetic databases only. A column or table the database lacks leaves its '
          'column blank.')
NOTE = (' LEXIS: this module adds Record Status, Edited At and Edit History, '
        'matched on Message ID within the same database. A row that names a latest revision is an older revision '
        'of an edited message: Record Status Earlier version (a live row, not recovered). The latest revision gets '
        'Edited At = Yes (which timestamp an edit row records is not verified, so no time is given; Signal - '
        "Message Edits shows each revision's Date Sent), also when the older rows are no longer in the database, "
        'and Edit History, one line per older revision still there, in revision_number order with its message _id '
        '(a multi-line body on one line). Synthetic tests only (tier 3). ' + SOURCE)


def columns(connection, table):
    return {row[1] for row in connection.execute(f'PRAGMA table_info({table})')}


def select(available, wanted):
    return ', '.join(f'message.{c}' if c in available else 'NULL' for c in wanted)


def name(names, recipient_id):
    return names.get(recipient_id) or f'Recipient {recipient_id}'


def _history(connection, available):
    """{latest revision _id: Edit History lines}: the body of every older revision pointing to it through
    latest_revision_id, in revision_number order (the app's own order). Live rows the database keeps, not carved."""
    out = {}
    if 'latest_revision_id' not in available:
        return out
    order = 'revision_number, _id' if 'revision_number' in available else '_id'
    for latest, revision, row_id, body in connection.execute(
            f"SELECT {select(available, ['latest_revision_id', 'revision_number', '_id', 'body'])} FROM message "
            f'WHERE latest_revision_id IS NOT NULL ORDER BY latest_revision_id, {order}'):
        revision = '' if revision is None else f'revision {revision} '   # no revision_number: none claimed
        out.setdefault(latest, []).append(
            f'Earlier Message ({revision}kept by the app as message {row_id}, reliability not '
            f"applicable, live row): {' '.join((body or '').splitlines())}")
    return out


def _extras(connection, names):
    available = columns(connection, 'message')
    try:   # a failure here must not blank the other columns
        history = _history(connection, available)
    except Exception as ex:  # pylint: disable=broad-exception-caught
        logfunc(f'LEXIS Signal: Edit History not read: {ex}')
        history = {}
    wanted = ('latest_revision_id', 'original_message_id')
    out = {}
    if not set(wanted) & available:
        return out
    for row_id, latest, original in connection.execute(
            f'SELECT message._id, {select(available, wanted)} FROM message'):
        edited = not latest and (row_id in history or bool(original and original != row_id))
        # spec 2026-11-03 §3.3: an older revision is an edit, never a recovered row; Edited At is Yes, not a time
        values = ('Earlier version' if latest else '', 'Yes' if edited else '', '\n'.join(history.get(row_id, ())))
        if any(values):
            out[row_id] = values
    return out


def extras(connection, names):
    """{message _id: the EXTRA_HEADERS values} for the rows with any of them; {} when they cannot be read."""
    try:
        return _extras(connection, names)
    except Exception as ex:  # pylint: disable=broad-exception-caught
        logfunc(f'LEXIS Signal: edit columns not read: {ex}')
        return {}


BLANK = ('',) * len(EXTRA_HEADERS)
_REV = '3653fea590163b7c002c'
