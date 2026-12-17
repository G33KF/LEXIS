# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: LOCKED Secret Calculator Vault (com.lkd.calculator), its hidden media and its index database.

The preferences file (lkd_locked_vault_preferences) is read by the public scripts/artifacts/lockedSecretCalculatorVault.py,
which upstream took from our proposal; this module keeps what that one does not read: the .locked_vault media folder and
the SQLCipher index locked_vault.db. Their decryption is a reserved module (lexis_lockedvault_cipher.py, sealed in
LVdec_LE, sealed inside an LE licence); without it the files are listed as not decrypted."""
__artifacts_v2__ = {
    "lkd_locked_vault_media": {
        "name": "Locked Secret Calculator Vault - Hidden Media",
        "description": "Media under the LOCKED Secret Calculator Vault .locked_vault folder, decided by "
                       "content and decrypted with the app's fixed key where needed.",
        "author": "@G33KF, Claude",
        "creation_date": "2026-10-30",
        "last_update_date": "2026-10-30",
        "requirements": "none",
        "category": "Encrypting Media Apps",
        "notes": "Files under .locked_vault are handled by content, not by their name prefix, because the "
                 "blog and the reference tool disagree about which prefix marks an encrypted file. A file "
                 "whose raw bytes are already a recognised media type is checked in as stored; otherwise, "
                 "when its length is a whole number of 16-byte blocks, it is decrypted whole with AES-128-CBC "
                 "(the same fixed key used as key and IV), and the PKCS7 padding is removed when the "
                 "unpadded bytes are the recognised media type. A file whose length is not a multiple of 16 "
                 "cannot be decrypted and is reported as such; decrypted bytes that are not a recognised "
                 "signature are reported but not output as media. Whether the app pads media, and whether the "
                 "IV is fixed or per-file, are not established on a device. Evidence tier: re-implemented from "
                 "the published technique and exercised on synthetic fixtures only; not run against a real "
                 "image. Duplicate external-storage spellings of one file are collapsed. Rows use the shared "
                 "vault media layout (encrypted original alongside its decrypted result); decrypted bytes are "
                 "checked into media/ and saved as a named copy under decrypted/locked_secret/, so a decrypted "
                 "file that is not a recognised media type is still written to disk in the clear. The "
                 "decryption is a reserved module, unlocked by an LE licence; without it an encrypted file "
                 "is listed as not decrypted, with that reason.",
        "paths": ('*/.locked_vault/*',),
        "output_types": "standard",
        "artifact_icon": "image",
    },
    "lkd_locked_vault_index": {
        "name": "Locked Secret Calculator Vault - Index Tables",
        "description": "Inventory of the LOCKED Secret Calculator Vault SQLCipher index (locked_vault.db): "
                       "each table with its row count and columns.",
        "author": "@G33KF, Claude",
        "creation_date": "2026-10-30",
        "last_update_date": "2026-10-30",
        "requirements": "sqlcipher3",
        "category": "Encrypting Media Apps",
        "notes": "locked_vault.db is a SQLCipher database opened with the ASCII string of the fixed vault key "
                 "as its passphrase, trying the SQLCipher 4 defaults then the version 3 parameter set, reusing "
                 "the HLD reader's open routine. The database's schema is not published, so this artifact only "
                 "inventories the tables it finds (name, row count, columns); it does not parse any table, "
                 "because the HLD-family table meanings (FILE_INFO, NOTE, BOOKMARK) are an inference until a "
                 "real image confirms them. If sqlcipher3 is not installed the artifact is disabled and "
                 "produces no rows. Opening the index is a reserved module, unlocked by an LE licence; "
                 "without it each index file gets one row saying so. Evidence tier: code-present, not run "
                 "against a real image.",
        "paths": ('*/locked_vault.db*',),
        "output_types": "standard",
        "artifact_icon": "database",
    },
}

import os

import scripts.filetype as filetype
from scripts.artifacts.hldPrivacySafe import _SQLCIPHER_AVAILABLE
from scripts.artifacts.storagePathViews import unique_files
from scripts.ilapfuncs import artifact_processor, logfunc, check_in_media
from scripts.lexis_artifacts.lexis_common import protected
from scripts.lexis_artifacts.lexis_vault_common import (
    VAULT_MEDIA_HEADERS, vault_media_row, check_in_decrypted, ST_STORED, ST_DECRYPTED, ST_UNREC)

_MARKER = '.locked_vault/'
_APP_SLUG = 'locked_secret'


RESERVED = 'Not decrypted: the decryption is a reserved module, unlocked by an LE licence'
_cipher = []


def cipher():
    """The reserved decryption (LVdec_LE, sealed inside an LE licence), loaded the first time a vault file needs it; None without
    an LE licence."""
    if not _cipher:
        _cipher.append(protected('LVdec_LE'))
    return _cipher[0]


def _dedup_vault_files(context, basename_filter=None):
    """unique_files plus a collapse of external-storage spellings keyed on the .locked_vault path."""
    found = []
    seen = {}
    for file_found in unique_files(context):
        file_found = str(file_found)
        if os.path.isdir(file_found) or file_found.endswith(('-wal', '-shm', '-journal')):
            continue
        if basename_filter and os.path.basename(file_found) != basename_filter:
            continue
        relative = context.get_relative_path(file_found).replace('\\', '/')
        marker = relative.split(_MARKER, 1)
        key = marker[1] if len(marker) == 2 else relative
        try:
            size = os.path.getsize(file_found)
        except OSError as error:
            logfunc(f'Locked Vault: could not size {file_found}: {error}')
            continue
        if seen.get(key) == size:
            continue
        seen.setdefault(key, size)
        found.append(file_found)
    return found


@artifact_processor
def lkd_locked_vault_media(context):
    rows_out = []
    source_path = ''
    for file_found in _dedup_vault_files(context):
        if os.path.basename(file_found).endswith('.db') or os.path.basename(file_found) == 'locked_vault.db':
            continue
        name = os.path.basename(file_found)
        enc_rel = context.get_relative_path(file_found).replace('\\', '/')
        after = enc_rel.split(_MARKER, 1)
        folder = after[1].split('/', 1)[0] if len(after) == 2 and '/' in after[1] else ''
        source_path = file_found
        try:
            with open(file_found, 'rb') as f:
                blob = f.read()
        except OSError as error:
            logfunc(f'Locked Vault: could not read {name}: {error}')
            continue
        size = len(blob)

        stored_kind = filetype.guess(blob)
        if stored_kind:
            ref = check_in_media(file_found, name, force_type=stored_kind.mime,
                                 force_extension=stored_kind.extension)
            rows_out.append(vault_media_row(ref, name, folder, enc_rel, size, ST_STORED,
                                            stored_kind.mime, '', enc_rel))
            continue
        if size == 0 or size % 16:
            rows_out.append(vault_media_row('', name, folder, enc_rel, size,
                                            'Not decrypted: length not a multiple of 16', source_rel=enc_rel))
            continue

        if not cipher():
            rows_out.append(vault_media_row('', name, folder, enc_rel, size, RESERVED, source_rel=enc_rel))
            continue
        decrypted, _padding = cipher().decrypt_media(blob)
        ref, mime, dec_rel = check_in_decrypted(context, file_found, decrypted, name, _APP_SLUG)
        status = ST_DECRYPTED if ref else ST_UNREC
        rows_out.append(vault_media_row(ref, name, folder, enc_rel, size, status, mime, dec_rel, enc_rel))

    return VAULT_MEDIA_HEADERS, rows_out, context.get_relative_path(source_path) if source_path else ''


@artifact_processor
def lkd_locked_vault_index(context):
    data_headers = ('Table', 'Row Count', 'Columns', 'Source File')
    if not _SQLCIPHER_AVAILABLE:
        logfunc('Locked Vault: sqlcipher3 not available, index inventory disabled')
        return data_headers, [], ''

    data_list = []
    source_path = ''
    for file_found in _dedup_vault_files(context, basename_filter='locked_vault.db'):
        if not cipher():
            data_list.append((RESERVED, '', '', context.get_relative_path(file_found)))
            source_path = file_found
            continue
        connection = cipher().open_index(file_found)
        if connection is None:
            continue
        source_path = file_found
        try:
            cursor = connection.cursor()
            tables = [r[0] for r in cursor.execute(
                "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name").fetchall()]
            for table in tables:
                columns = [r[1] for r in cursor.execute(f'PRAGMA table_info("{table}")').fetchall()]
                count = cursor.execute(f'SELECT count(*) FROM "{table}"').fetchone()[0]
                data_list.append((table, count, ', '.join(columns), context.get_relative_path(file_found)))
        except Exception as error:  # pylint: disable=broad-exception-caught
            logfunc(f'Locked Vault: could not inventory {os.path.basename(file_found)}: {error}')
        finally:
            try:
                connection.close()
            except Exception:  # pylint: disable=broad-exception-caught
                pass

    return data_headers, data_list, context.get_relative_path(source_path) if source_path else ''
_REV = 'a08170bd6b59a505ed5e'
