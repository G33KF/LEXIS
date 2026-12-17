# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""Shared encrypted<->decrypted view for the LEXIS vault readers.

Every vault media artifact returns VAULT_MEDIA_HEADERS so LAVA/LEXIS renders them
identically across apps: the encrypted original and its decrypted result side by side.

This module has no ``__artifacts_v2__`` block, so the plugin loader skips it as an
artifact and only the other vault modules import it.
"""
import hashlib
import os

import scripts.filetype as filetype
from scripts.ilapfuncs import check_in_embedded_media, logfunc

VAULT_MEDIA_HEADERS = (
    ('Media', 'media'), 'File Name', 'Vault Folder', 'Encrypted Source', 'Stored Size',
    'Decryption Status', 'Detected Type', 'Decrypted File', 'Source Path',
)

ST_DECRYPTED = 'Decrypted'
ST_LOCKED = 'Locked (no PIN)'
ST_STORED = 'Recognised as stored'
ST_UNREC = 'Decrypted, not recognised'


def vault_media_row(media_ref, name, folder, encrypted_rel, size, status,
                    mime='', decrypted_rel='', source_rel=''):
    """One row in the shared contract; argument order == header order."""
    return (media_ref or '', name, folder or '', encrypted_rel, size, status,
            mime or '', decrypted_rel or '', source_rel or encrypted_rel)


def _safe_name(name):
    """A single path component that cannot climb out of its folder.

    basename strips any directory part, and the separators are then neutralised; a name
    that is empty or all dots ('.', '..', ...) would still address the parent, so it is
    replaced outright. The result is guaranteed to stay inside the caller's folder.
    """
    safe = os.path.basename(name).replace('\\', '_').replace('/', '_')
    if not safe or set(safe) == {'.'}:
        return 'file'
    return safe


def save_decrypted_copy(context, app_slug, name, data, source=''):
    """Write a named plaintext copy under <report>/decrypted/<app>/<name>.

    When that name is already taken (the same file name in another vault folder), the copy is
    named <8 hex of sha1(source)>_<name> instead, so no row points at another file's bytes.
    Returns the path RELATIVE to the report root (never absolute: an absolute path would
    leak the examiner's folders into the report). '' on failure.
    """
    rel = os.path.join('decrypted', app_slug, _safe_name(name))
    dest = os.path.join(context.get_output_params().output_folder_base, rel)
    if source and os.path.exists(dest):
        tag = hashlib.sha1(source.encode('utf-8', 'surrogatepass')).hexdigest()[:8]
        rel = os.path.join('decrypted', app_slug, f'{tag}_{_safe_name(name)}')
        dest = os.path.join(context.get_output_params().output_folder_base, rel)
    try:
        os.makedirs(os.path.dirname(dest), exist_ok=True)
        with open(dest, 'wb') as handle:
            handle.write(data)
    except OSError as error:
        logfunc(f'Vault: could not save decrypted copy {rel}: {error}')
        return ''
    return rel.replace('\\', '/')


def check_in_decrypted(context, source_file, data, name, app_slug):
    """Check decrypted bytes into the report (media/ + thumbnail) AND save a named copy.

    Returns (media_ref, mime, decrypted_rel). media_ref is '' when the bytes are not a
    recognised media type; the named copy is still written so the plaintext is on disk.
    """
    decrypted_rel = save_decrypted_copy(context, app_slug, name, data, source_file)
    kind = filetype.guess(data)
    if not kind:
        return '', '', decrypted_rel
    ref = check_in_embedded_media(source_file, data, f'{name}.{kind.extension}',
                                  force_type=kind.mime, force_extension=kind.extension)
    return (ref or ''), kind.mime, decrypted_rel
_REV = 'cec417b700657191d382'
