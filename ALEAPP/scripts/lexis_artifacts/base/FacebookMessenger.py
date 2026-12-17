"""LEXIS base of scripts/artifacts/FacebookMessenger.py. Not a plugin (lexis_artifacts/base is not scanned): LEXIS_Carved
loads it in place of the original (lexis_common.load_base). Every artifact is the standard one except Chats
(msys_database), which gains Chat Type after Thread Key."""
# pylint: disable=protected-access
from scripts.ilapfuncs import artifact_processor, open_sqlite_db_readonly
from scripts.lexis_artifacts.lexis_common import HERE, load

_std = load(HERE.parent / 'artifacts' / 'FacebookMessenger.py', 'lexis_messenger_standard')
globals().update({k: v for k, v in vars(_std).items() if not k.startswith('__')})
__artifacts_v2__ = _std.__artifacts_v2__

NOTE = (' LEXIS: Chat Type is Group when the participants table of the database a row was read from names more than '
        'two distinct contact_id for the row\'s thread_key (the account and at least two others), and blank '
        'otherwise: the table holds the members it holds now, so two or fewer does not prove a one-to-one chat, and '
        'threads.thread_type is not used because its values are not published. Where a row was found in several '
        'databases the largest count is used. On the tested images no thread had more than two participants, so the '
        'Group value is code-present only (tier 3).')


def members(context):
    """Per Source File value of a database: thread_key -> distinct contact_id in its participants table."""
    counts = {}
    for file_found in map(str, _std.unique_files(context)):
        if file_found.endswith(('-shm', '-wal')) or 'msys_database_' not in file_found:
            continue
        db = open_sqlite_db_readonly(file_found)
        try:
            rows = _std._q(db.cursor(), 'SELECT thread_key, COUNT(DISTINCT contact_id) FROM participants '
                                        'GROUP BY thread_key')
        finally:
            db.close()
        counts[_std._src(file_found, None)] = {str(key): n for key, n in rows}
    return counts


@artifact_processor
def get_fb_msys_chats(context):
    """The standard rows with Chat Type after Thread Key."""
    headers, rows, source = _std.get_fb_msys_chats.__wrapped__(context)
    counts = members(context)
    at = headers.index('Thread Key') + 1

    def chat_type(row):   # Source File (last) joins every database the merged row was found in with '; '
        most = max((counts.get(path, {}).get(str(row[at - 1]), 0) for path in str(row[-1] or '').split('; ')),
                   default=0)
        return 'Group' if most > 2 else ''
    return ((*headers[:at], 'Chat Type', *headers[at:]),
            [(*row[:at], chat_type(row), *row[at:]) for row in rows], source)


__artifacts_v2__['get_fb_msys_chats']['notes'] += NOTE

