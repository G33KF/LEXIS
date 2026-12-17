"""LEXIS: androidEmail, and the HONOR Email accounts no public module reads.

Android Email - Messages and Android Email - Recipient Addresses are the public scripts/artifacts/androidEmail.py
(which reads com.android.email and HONOR Email, com.hihonor.email) with lexis_artifacts/patches/androidEmail.diff
applied at run time (lexis_common.extend): Server Timestamp, Snippet and Attachment Details after the public message
columns. Here the messages also get the deleted records of EmailProvider.db and EmailProviderBody.db carved
(lexis_carving.with_carving). When the patch no longer applies, the public module runs under its own name. LEXIS's own
key: HONOR Email - Accounts (EmailProvider.db and EmailProviderBackup.db, whether a password is stored, never its
value)."""
import os
import re
import sqlite3

from scripts.ilapfuncs import artifact_processor, logfunc, open_sqlite_db_readonly
from scripts.artifacts.storagePathViews import canonical_path
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'androidEmail')
carving = load(HERE / 'lexis_carving.py', 'lexis_carving_helper_honoremail')
_STORAGE = re.compile('\x00([^\x00]+)\x00')


def _stores(files, name):
    """{storage class and Android user: path} of the database named name: of the spellings of one app folder
    (/data/data and /data/user/0) the one storagePathViews keeps, so each Android user's store is read once."""
    best = {}
    for path in map(str, files):
        if os.path.basename(path) != name:
            continue
        key, rank = canonical_path(path)
        match = _STORAGE.search(key)
        container = match.group(1) if match else os.path.dirname(path)
        if container not in best or rank < best[container][0]:
            best[container] = (rank, path)
    return {c: p for c, (_, p) in sorted(best.items())}


def _carved(key):
    """The patched artifact key with the deleted records of each EmailProvider.db and EmailProviderBody.db carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        files = context.get_files_found()
        stores = [p for name in ('EmailProvider.db', 'EmailProviderBody.db') for p in _stores(files, name).values()]
        return carving.with_carving(run, context, key, stores)
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


if 'androidEmailMessages' in __artifacts_v2__:  # absent when the patch no longer applies
    androidEmailMessages = _carved('androidEmailMessages')

__artifacts_v2__['honorEmailAccounts'] = {
    "name": "HONOR Email - Accounts",
    "description": "Accounts of the HONOR Email app: address, display and sender name, and the receive and send "
                   "servers with their login",
    "author": "@G33KF, Claude",
    "creation_date": "2026-11-04",
    "last_update_date": "2026-12-14",
    "requirements": "none",
    "category": "Email",
    "notes": "Account joined to HostAuth through hostAuthKeyRecv and hostAuthKeySend, one row per account, read "
             "from EmailProvider.db and from EmailProviderBackup.db (Store names the file). Password Stored is "
             "whether HostAuth.password holds a value; the value itself is not reported (it stays in the "
             "database). Real data (tier 1): one account in each store, both servers with an "
             "empty password. The public Android Email - Accounts reads com.android.email only and reports the "
             "password value; this one reads com.hihonor.email and reports only whether one is stored.",
    "paths": ('*/com.hihonor.email/databases/EmailProvider.db*', '*/com.hihonor.email/databases/EmailProviderBackup.db*'),
    "output_types": "standard",
    "artifact_icon": "user",
}


_ACCOUNTS = '''
SELECT a.displayName, a.emailAddress, a.senderName, r.protocol, r.address, r.port, r.login, r.password,
       s.protocol, s.address, s.port, s.login, s.password, a.protocolVersion, a._id
FROM Account a
LEFT JOIN HostAuth r ON r._id = a.hostAuthKeyRecv
LEFT JOIN HostAuth s ON s._id = a.hostAuthKeySend'''


def _stored(value):
    return 'no' if value in (None, '') else 'yes'


@artifact_processor
def honorEmailAccounts(context):
    headers = ('Display Name', 'Email Address', 'Sender Name', 'Receive Protocol', 'Receive Server', 'Receive Port',
               'Receive Login', 'Receive Password Stored', 'Send Protocol', 'Send Server', 'Send Port', 'Send Login',
               'Send Password Stored', 'Protocol Version', 'Account Row ID', 'Store', 'Source File')
    rows, sources = [], []
    for name in ('EmailProvider.db', 'EmailProviderBackup.db'):
        for path in _stores(context.get_files_found(), name).values():
            db = open_sqlite_db_readonly(path)
            if db is None:
                continue
            try:
                found = db.execute(_ACCOUNTS).fetchall()
            except sqlite3.Error as ex:
                logfunc(f'HONOR Email: {context.get_relative_path(path)}: {ex}')
                continue
            finally:
                db.close()
            sources.append(path)
            for r in found:
                rows.append(tuple('' if v is None else v for v in r[:7]) + (_stored(r[7]),)
                            + tuple('' if v is None else v for v in r[8:12]) + (_stored(r[12]),)
                            + ('' if r[13] is None else r[13], r[14], name, context.get_relative_path(path)))
    return headers, rows, '\n'.join(sources)
