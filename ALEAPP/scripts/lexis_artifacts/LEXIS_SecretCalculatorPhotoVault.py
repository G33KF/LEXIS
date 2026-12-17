"""LEXIS: secretCalculatorPhotoVault, and the vault key and on-demand unlock of Secret Calculator Photo Vault.

Secret Calculator Photo Vault - File Inventory is the public scripts/artifacts/secretCalculatorPhotoVault.py with
lexis_artifacts/patches/secretCalculatorPhotoVault.diff applied at run time (lexis_common.extend): the upstream
columns first with their values, then the vault columns (Media, Encrypted Source, Decryption Status, Detected Type,
Decrypted File) that the LEXIS reader fills in when a file is decrypted (VaultCatalog, VaultOverlay). When the patch
no longer applies, the public module runs under its own name. Vault Key and Unlock (on demand) are LEXIS's own keys;
lexis_vault_recover.py imports the key helpers from here.

The PIN unwrap and the media decryption are a reserved module (lexis_photovault_cipher.py, sealed in
PVdec_LE, sealed inside an LE licence); without it the unlock artifact lists every file as not
decrypted."""
import base64
import os
import xml.etree.ElementTree as ET

from scripts.ilapfuncs import artifact_processor, logfunc
from scripts.lexis_artifacts.lexis_common import extend, protected
from scripts.lexis_artifacts.lexis_vault_common import (
    VAULT_MEDIA_HEADERS, vault_media_row, check_in_decrypted,
    ST_DECRYPTED, ST_LOCKED, ST_UNREC)

__artifacts_v2__ = {}
base = extend(globals(), 'secretCalculatorPhotoVault')
if 'secretcalcphotovault' in __artifacts_v2__:  # empty when the patch no longer applies
    __artifacts_v2__['secretcalcphotovault']['notes'] += (
        ' LEXIS: Encrypted Source is the stored file as LEXIS names it, Decryption Status is Locked (no PIN) '
        'until the Unlock artifact or the LEXIS reader decrypts it with a known PIN; Media, Detected Type and '
        'Decrypted File are then filled in by the reader.')

__artifacts_v2__.update({
    "secretcalcphotovault_key": {
        "name": "Secret Calculator Photo Vault - Vault Key",
        "description": "The Secret Calculator Photo Vault key material from AppPreferences.xml. Reports the "
                       "material only; PIN recovery happens in the separate lexis_vault_recover.py tool, "
                       "not at parse.",
        "author": "@G33KF, Claude",
        "creation_date": "2026-10-30",
        "last_update_date": "2026-12-14",
        "requirements": "none",
        "category": "Photos & Media",
        "notes": "Reports the PBKDF2 salt, the wrapped master-key blob and the stored key hash from "
                 "shared_prefs/AppPreferences.xml. A default parse does not brute-force the PIN, so the PIN "
                 "column is not populated here; the \"PIN Recovery\" column points to lexis_vault_recover.py. "
                 "The wrapped-key material is surfaced so an operator can also crack a longer PIN offline. "
                 "The app wraps a 32-byte master media key under a key derived from the numeric PIN "
                 "(PBKDF2-HMAC-SHA256, 4096 iterations); the PIN is not stored in any recoverable form. "
                 "Evidence tier and layout caveats are the same as the inventory artifact.",
        "paths": ('*/com.photovault.secret.calculator/shared_prefs/AppPreferences.xml',),
        "output_types": "standard",
        "artifact_icon": "key",
    },
    "secretcalcphotovault_unlock": {
        "name": "Secret Calculator Photo Vault - Unlock (on demand)",
        "description": "Decrypts the Secret Calculator Photo Vault media once the PIN is known. "
                       "Deterministic only: it takes a supplied PIN and never searches. Runs only when "
                       "the examiner requests it from LEXIS.",
        "author": "@G33KF, Claude",
        "creation_date": "2026-10-31",
        "last_update_date": "2026-12-14",
        "requirements": "none",
        "category": "Photos & Media",
        "notes": "This artifact is deterministic and does no searching. It is inert during a normal parse "
                 "(no rows) unless LEXIS supplies a known PIN in the environment variable LEXIS_VAULT_PIN. "
                 "The PIN search (dictionary, numeric brute) is not in this artifact: the LEXIS reader runs it "
                 "on demand with an LE licence (right-click the vault inventory, Vault) and decrypts the media "
                 "itself; a PIN known from elsewhere can be given here in LEXIS_VAULT_PIN. The supplied PIN derives a "
                 "wrapping key, unwraps the master key with AES-256-GCM, and is used only when SHA-256 of the "
                 "unwrapped key matches the stored hash; a PIN that does not verify leaves every file Locked. "
                 "Each media file uses the Facebook Conceal layout (2-byte header, 12-byte IV, ciphertext, "
                 "16-byte GCM tag); the tag covers an entity name the file does not store, so it is not "
                 "verified and media is output only when the decrypted bytes begin with a signature the tool "
                 "recognises - a recognised signature does not prove the whole file decrypted correctly. "
                 "Decrypted files are checked into the report (media/ and a named copy under "
                 "decrypted/secret_calculator/). Evidence tier: re-implemented from the 4n6chewtoy tool's "
                 "source and round-tripped on synthetic fixtures only; not run against a real image. The XML "
                 "key names, the stored-hash encoding and the PIN byte encoding are taken from that tool and "
                 "not confirmed against a real AppPreferences.xml.",
        "paths": ('*/com.photovault.secret.calculator/shared_prefs/AppPreferences.xml',
                  '*/com.photovault.secret.calculator/files/calculator_encrypted_DoNotDelete/*'),
        "output_types": "standard",
        "artifact_icon": "unlock",
    },
})

_ENC_DIR = 'calculator_encrypted_DoNotDelete'
_APP_SLUG = 'secret_calculator'

RESERVED = 'Not decrypted: the decryption is a reserved module, unlocked by an LE licence'
_cipher = []


def cipher():
    """The reserved decryption (PVdec_LE, sealed inside an LE licence), loaded the first time a vault file needs it; None without
    an LE licence."""
    if not _cipher:
        _cipher.append(protected('PVdec_LE'))
    return _cipher[0]


_PREF_SALT = 'pbkdf2_salt'
_PREF_WRAPPED = 'symmetric_encrypted_files_encryption_key'
_PREF_HASH = 'hashed_files_encryption_key'


def _read_prefs(xml_path):
    """Return the three base64-decoded key fields from AppPreferences.xml, or None if any is absent/bad."""
    try:
        root = ET.parse(xml_path).getroot()
    except (ET.ParseError, ValueError, OSError):
        return None
    out = {}
    for name in (_PREF_SALT, _PREF_WRAPPED, _PREF_HASH):
        el = root.find(f'./string[@name="{name}"]')
        if el is None or not el.text:
            return None
        try:
            out[name] = base64.b64decode(el.text)
        except ValueError:  # binascii.Error is a ValueError subclass
            return None
    return out


def _unwrap_master_key(pin, salt, wrapped):
    """Delegate to the cipher module; without LE, return b''."""
    c = cipher()
    return c.unwrap_master_key(pin, salt, wrapped) if c else b''


def _supplied_pin():
    """The known PIN LEXIS passes in for a deterministic decrypt, or '' when none was supplied."""
    return os.environ.get('LEXIS_VAULT_PIN', '').strip()


def _master_from_pin(prefs, pin):
    """Delegate to the cipher module; without LE, return b''."""
    c = cipher()
    return c.master_from_pin(prefs[_PREF_SALT], prefs[_PREF_WRAPPED], prefs[_PREF_HASH], pin) if c else b''


def _iter_encrypted(context):
    for file_found in context.get_files_found():
        file_found = str(file_found)
        if _ENC_DIR in file_found and os.path.isfile(file_found):
            yield file_found


def _find_prefs(context):
    for file_found in context.get_files_found():
        if os.path.basename(str(file_found)) == 'AppPreferences.xml':
            prefs = _read_prefs(str(file_found))
            if prefs:
                return prefs
    return None


@artifact_processor
def secretcalcphotovault_key(context):
    headers = ('PIN Recovery', 'PBKDF2 Salt (hex)', 'Wrapped Key (base64)', 'Stored Key Hash (hex)',
               'Source Path')
    rows, source = [], ''
    for file_found in context.get_files_found():
        file_found = str(file_found)
        if os.path.basename(file_found) != 'AppPreferences.xml' or not os.path.isfile(file_found):
            continue
        source = file_found
        rel = context.get_relative_path(file_found)
        prefs = _read_prefs(file_found)
        if not prefs:
            rows.append(('Prefs unreadable', '', '', '', rel))
            continue
        rows.append(('Unlock in LEXIS: Vault on the inventory (LE licence)', prefs[_PREF_SALT].hex(),
                     base64.b64encode(prefs[_PREF_WRAPPED]).decode('ascii'),
                     prefs[_PREF_HASH].hex(), rel))
    return headers, rows, context.get_relative_path(source) if source else ''


@artifact_processor
def secretcalcphotovault_unlock(context):
    pin = _supplied_pin()
    if not pin:
        return VAULT_MEDIA_HEADERS, [], ''
    if not cipher():
        rows, source = [], ''
        for file_found in _iter_encrypted(context):
            source = file_found
            name = os.path.basename(file_found)
            enc_rel = context.get_relative_path(file_found)
            size = os.path.getsize(file_found)
            rows.append(vault_media_row('', name, '', enc_rel, size, RESERVED, source_rel=enc_rel))
        return VAULT_MEDIA_HEADERS, rows, context.get_relative_path(source) if source else ''
    prefs = _find_prefs(context)
    master = _master_from_pin(prefs, pin) if prefs else b''
    rows, source = [], ''
    for file_found in _iter_encrypted(context):
        source = file_found
        name = os.path.basename(file_found)
        enc_rel = context.get_relative_path(file_found)
        try:
            with open(file_found, 'rb') as handle:
                blob = handle.read()
        except OSError as error:
            logfunc(f'Secret Calculator unlock: cannot read {name}: {error}')
            continue
        size = len(blob)
        if not master:
            rows.append(vault_media_row('', name, '', enc_rel, size, ST_LOCKED, source_rel=enc_rel))
            continue
        plain = cipher().decrypt_media(master, blob)
        if plain is None:
            rows.append(vault_media_row('', name, '', enc_rel, size, 'Not decrypted: too short',
                                        source_rel=enc_rel))
            continue
        ref, mime, dec_rel = check_in_decrypted(context, file_found, plain, name, _APP_SLUG)
        status = ST_DECRYPTED if ref else ST_UNREC
        rows.append(vault_media_row(ref, name, '', enc_rel, size, status, mime, dec_rel, enc_rel))
    return VAULT_MEDIA_HEADERS, rows, context.get_relative_path(source) if source else ''
