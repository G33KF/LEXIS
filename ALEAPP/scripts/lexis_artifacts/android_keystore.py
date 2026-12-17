# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""Keys from an examiner-supplied Android keystore export.

Android apps keep their secrets wrapped by keys held in the Keystore, which a file system
extraction does not carry in usable form. Extraction tools that can reach the Keystore
export what they unwrapped as a separate file; the examiner supplies it with --keystore
(or the field in the GUI) and artifacts read it through here.

The layout read is a JSON object, alone or as the single member of a zip, as
acquisition tools write it: one key per package, each holding a list of entries with result_type,
key_name, description, and the encrypted_data and decrypted_data of the blob as hex.

What artifacts use today is the AndroidX EncryptedSharedPreferences layout. Decrypting
those files with the export is a reserved module (lexis_keystore_cipher.py, sealed in
KSdec_LE, sealed inside an LE licence); without it the files are listed as not
decrypted.
"""
import json
import zipfile

from scripts.ilapfuncs import logfunc
from scripts.lexis_artifacts.lexis_common import protected

KEY_KEYSET = '__androidx_security_crypto_encrypted_prefs_key_keyset__'
VALUE_KEYSET = '__androidx_security_crypto_encrypted_prefs_value_keyset__'
NULL_VALUE = '__NULL__'

_path = None
_entries = None


def set_path(path):
    """Records the keystore export the examiner supplied, or None."""
    global _path, _entries  # pylint: disable=global-statement
    _path, _entries = path, None


def get_path():
    """The examiner-supplied keystore path, or None when none was given."""
    return _path


def entries():
    """The export's entries as dicts with package, result_type, key_name, description,
    encrypted and decrypted (bytes). Empty when none was supplied or it cannot be read."""
    global _entries  # pylint: disable=global-statement
    if _entries is None:
        _entries = _load(_path) if _path else []
    return _entries


def _load(path):
    try:
        if zipfile.is_zipfile(path):
            with zipfile.ZipFile(path) as archive:
                documents = [archive.read(name) for name in archive.namelist()
                             if not name.endswith('/')]
        else:
            with open(path, 'rb') as handle:
                documents = [handle.read()]
    except OSError as ex:
        logfunc(f'Keystore: could not read {path}: {ex}')
        return []
    found = []
    for document in documents:
        try:
            parsed = json.loads(document.decode('utf-8-sig'))
        except (UnicodeDecodeError, ValueError):
            continue
        if not isinstance(parsed, dict):
            continue
        for package, items in parsed.items():
            for item in items if isinstance(items, list) else []:
                if not isinstance(item, dict):
                    continue
                try:
                    encrypted = bytes.fromhex(item.get('encrypted_data') or '')
                    decrypted = bytes.fromhex(item.get('decrypted_data') or '')
                except ValueError:
                    encrypted = decrypted = b''
                found.append({'package': package,
                              'result_type': str(item.get('result_type') or ''),
                              'key_name': str(item.get('key_name') or ''),
                              'description': str(item.get('description') or ''),
                              'encrypted': encrypted, 'decrypted': decrypted})
    if not found:
        logfunc(f'Keystore: {path} holds no entries in a supported layout')
    return found


def report_supplied_keystore():
    """Logs what the supplied keystore holds, once, at the start of the run."""
    if not _path:
        return
    found = entries()
    if found:
        usable = sum(1 for entry in found if entry['decrypted'])
        packages = len({entry['package'] for entry in found})
        logfunc(f'Keystore: {len(found)} entries for {packages} packages read from {_path}, '
                f'{usable} with a decrypted key')


_cipher = []


def cipher():
    """The reserved decryption of EncryptedSharedPreferences (KSdec_LE, sealed inside an LE licence), loaded the first time a file
    needs it; None without an LE licence."""
    if not _cipher:
        _cipher.append(protected('KSdec_LE'))
    return _cipher[0]
_REV = '9cee3202d1c4230822fa'
