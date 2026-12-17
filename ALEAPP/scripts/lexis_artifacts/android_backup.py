# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""Android backup files (.ab), as ``adb backup`` writes them.

A text header, then the payload: AES-256 encrypted when a backup password was set,
deflated when compressed, and a tar inside. The format follows AOSP (Apache-2.0) at
commit 1cdfff555f4a21f71ccc978290e2e212e2f8b168 of platform_frameworks_base:
services/backup/java/com/android/server/backup/restore/PerformAdbRestoreTask.java
(header lines) and core/java/android/app/backup/FullBackup.java (the domain tokens below).
The decryption of an encrypted payload is a reserved module (lexis_android_backup_cipher.py,
ABdec_LE, sealed inside an LE licence): without an LE licence an encrypted backup is refused with
that reason, and an unencrypted one is read.

decode() writes the tar out as a plain tar whose member names say where each tree lives on
the device (apps/<pkg>/db/x -> data/data/<pkg>/databases/x), so the artifacts' paths find
them, and returns the original and new name of every member so the renaming is on record.
"""
import io
import tarfile
import zlib

from scripts.lexis_artifacts.lexis_common import protected

MAGIC = b'ANDROID BACKUP\n'

# FullBackup.java domain tokens -> the tree on the device. User 0 is assumed: the .ab
# header does not record which user was backed up.
_APP_TREES = {
    'r': 'data/data/{}', 'f': 'data/data/{}/files', 'db': 'data/data/{}/databases',
    'sp': 'data/data/{}/shared_prefs', 'c': 'data/data/{}/cache', 'nb': 'data/data/{}/no_backup',
    'd_r': 'data/user_de/0/{}', 'd_f': 'data/user_de/0/{}/files', 'd_db': 'data/user_de/0/{}/databases',
    'd_sp': 'data/user_de/0/{}/shared_prefs', 'd_c': 'data/user_de/0/{}/cache',
    'd_nb': 'data/user_de/0/{}/no_backup',
    'ef': 'storage/emulated/0/Android/data/{}/files', 'obb': 'storage/emulated/0/Android/obb/{}',
    'a': 'data/app/{}',
}


class BackupError(ValueError):
    """The file is not an Android backup, or the password does not open it."""


def device_path(name):
    """Where a backup member lives on the device; names outside the known domains are kept."""
    parts = name.split('/')
    if len(parts) >= 3 and parts[0] == 'apps' and parts[2] in _APP_TREES:
        return '/'.join([_APP_TREES[parts[2]].format(parts[1])] + parts[3:])
    if len(parts) >= 2 and parts[0] == 'shared':
        rest = parts[1:] if parts[1].isdigit() else ['0'] + parts[1:]
        return '/'.join(['storage/emulated'] + rest)
    return name                                 # apps/<pkg>/_manifest, apps/<pkg>/k/..., anything else


def read_header(fp):
    """The header as a dict, the file positioned at the payload."""
    if fp.read(len(MAGIC)) != MAGIC:
        raise BackupError('not an Android backup: the file does not start with "ANDROID BACKUP"')

    def line():
        return fp.readline(4096).rstrip(b'\n').decode('ascii', 'replace')

    try:
        header = {'version': int(line()), 'compressed': int(line()) != 0, 'encryption': line()}
        if header['encryption'] == 'AES-256':
            header.update(user_salt=bytes.fromhex(line()), checksum_salt=bytes.fromhex(line()),
                          rounds=int(line()), user_iv=bytes.fromhex(line()), key_blob=bytes.fromhex(line()))
    except ValueError as ex:
        raise BackupError(f'malformed Android backup header ({ex})') from ex
    if header['encryption'] not in ('none', 'AES-256'):
        raise BackupError(f'unknown backup encryption "{header["encryption"]}"')
    return header


def _unpad(data):
    n = data[-1] if data else 0
    return data[:-n] if 1 <= n <= 16 and data.endswith(bytes([n]) * n) else None


RESERVED = ('this Android backup is encrypted, and its decryption is a reserved module, unlocked by an LE licence '
            '(Tools > Plugins)')
_cipher = []


def cipher():
    """The reserved decryption module (ABdec_LE, sealed inside an LE licence), loaded the first time an encrypted backup needs it;
    None without an LE licence."""
    if not _cipher:
        _cipher.append(protected('ABdec_LE'))
    return _cipher[0]


def unlock(header, password):
    """(payload key, payload IV) for an encrypted backup. Raises BackupError for a wrong password, or when the
    reserved decryption module is not unlocked."""
    if not cipher():
        raise BackupError(RESERVED)
    found = cipher().unlock(header, password)
    if not found:
        raise BackupError('the password does not open this Android backup')
    return found


class _Payload(io.RawIOBase):
    """The payload decrypted and inflated, read front to back."""

    def __init__(self, fp, header, password):
        super().__init__()
        self._fp, self._buf, self._done, self._cipher = fp, b'', False, None
        if header['encryption'] == 'AES-256':
            key, iv = unlock(header, password)   # raises first when the reserved module is not unlocked
            self._cipher = cipher().decryptor(key, iv)
        self._held = b''                         # the last cipher block, unpadded only at the end
        self._inflate = zlib.decompressobj() if header['compressed'] else None
        self.truncated = False

    def readable(self):
        return True

    def _next(self):
        raw = self._fp.read(1 << 20)
        if self._cipher:
            data = self._held + raw
            cut = len(data) - 16 if raw else len(data)
            cut -= cut % 16
            plain, self._held = self._cipher.decrypt(data[:cut]), data[cut:]
            if not raw:
                if self._held:                  # a ciphertext that does not end on a block
                    self.truncated = True
                plain = _unpad(plain) if plain else plain
                if plain is None:
                    self.truncated, plain = True, b''
        else:
            plain = raw
        if self._inflate:
            plain = self._inflate.decompress(plain)
            if not raw:
                plain += self._inflate.flush()
                self.truncated |= not self._inflate.eof
        return plain, not raw

    def readinto(self, b):
        while not self._buf and not self._done:
            self._buf, self._done = self._next()
        n = min(len(b), len(self._buf))
        b[:n], self._buf = self._buf[:n], self._buf[n:]
        return n


def decode(ab_path, out_tar, password=None):
    """Write the backup's files to out_tar under their device paths.

    Returns (header, renamed, truncated): renamed lists (name in the backup, name written)
    for every member, and truncated says the payload ended early, which an interrupted
    ``adb backup`` leaves; what was read up to there is kept.
    """
    renamed, truncated, cut = [], False, None
    with open(ab_path, 'rb') as fp:
        header = read_header(fp)
        if header['encryption'] == 'AES-256' and not password:
            raise BackupError('this Android backup is encrypted; give its password with '
                              '--image_password_file or --image_password_env')
        payload = _Payload(fp, header, password)
        with tarfile.open(out_tar, 'w', format=tarfile.PAX_FORMAT) as dst:
            try:
                src = tarfile.open(fileobj=io.BufferedReader(payload, 1 << 20), mode='r|')
                for member in src:
                    if member.name.startswith('/') or '..' in member.name.split('/'):
                        renamed.append((member.name, ''))
                        continue
                    original, member.name = member.name, device_path(member.name)
                    renamed.append((original, member.name))
                    cut = dst.fileobj.tell(), dst.offset
                    dst.addfile(member, src.extractfile(member) if member.isreg() else None)
                    cut = None
            except (tarfile.ReadError, EOFError, zlib.error):
                truncated = True
                if cut:  # a member cut short: drop its header and part, or the tar cannot be read back
                    dst.fileobj.seek(cut[0])
                    dst.fileobj.truncate()
                    dst.offset = cut[1]
                    renamed.pop()
        truncated |= payload.truncated
    return header, renamed, truncated

_REV = '65d4b2aa9e752d34e362'
