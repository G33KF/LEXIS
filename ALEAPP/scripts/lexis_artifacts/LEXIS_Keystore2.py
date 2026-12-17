"""LEXIS: Android Keystore2, data/misc/keystore. Keystore Key Entries (androidKeystore2Keys) and Keystore Legacy Store
(androidKeystoreLegacyStore, the vpnprofilestore.sqlite entries upstream reads since our proposal), both the public
androidKeystore.py run unchanged, get the deleted records of their database carved (lexis_carving.with_carving). No key
material is read."""
# pylint: disable=protected-access  # the private copy's own helpers, and lexis_carving's temporary folder
import copy
import os

from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base

__artifacts_v2__ = {}
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_keystore2')
_std = load_base('androidKeystore', 'lexis_keystore2_base')
_CARVED = ('carved (older page versions in the main file and the write-ahead log, free space of pages, freed pages) '
           'and read with this artifact\'s own code: such rows have Record Status Deleted, Recovered Via carving and '
           'Recovered naming each table they need with its reliability; these columns are empty on live rows. ')
_NOTES = {
    'androidKeystore2Keys': ' LEXIS: the deleted records of persistent.sqlite (keyentry and the tables this artifact '
                            'joins to it) are ' + _CARVED + 'A carved record that would only add to a live key\'s row '
                            '(a deleted grant of a live key) is not shown. Tested on synthetic databases only. ',
    'androidKeystoreLegacyStore': ' LEXIS: the deleted records of the profiles table of vpnprofilestore.sqlite are '
                                  + _CARVED + 'Tested on synthetic databases only. ',
}
for _key, _note in _NOTES.items():
    _info = copy.deepcopy(_std.__artifacts_v2__[_key])
    _info['notes'] = (_info.get('notes') or '') + _note + tables.carving.KNOWN_LIMIT
    _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info.get('author', '')}, @G33KF, Claude".split(',')
                                              if a.strip()))
    __artifacts_v2__[_key] = _info
__artifacts_v2__['androidKeystore2Keys']['last_update_date'] = '2026-12-04'


_ROOTS = set()  # the data roots of the packages.list files of the runs


def _packages_by_root(files_found, _public=_std._packages_by_root):
    found = _public(files_found)
    _ROOTS.update(found)
    return found


def _data_root(path, marker, _public=_std._data_root):
    """The public data root; for a carving copy (lexis_carving's temporary folder, then one folder per copy, then the
    database's path inside the extraction) the root of the packages.list with the same relative part, so a carved key
    is resolved to its owner as the live ones are."""
    root, temp = _public(path, marker), tables.carving._TEMP[:1]
    temp = temp[0].replace(os.sep, '/').rstrip('/') + '/' if temp else None
    if root is None or temp is None or not os.path.normcase(root).startswith(os.path.normcase(temp)):
        return root
    rel = root[len(temp):].split('/', 1)[-1]
    return next((r for r in sorted(_ROOTS) if r.replace(os.sep, '/').endswith('/' + rel)), root)


_std._packages_by_root, _std._data_root = _packages_by_root, _data_root


@artifact_processor
def androidKeystore2Keys(context):
    _ROOTS.clear()  # this run's packages.list roots only: never an earlier case's
    return tables.carving.with_carving(_std.androidKeystore2Keys.__wrapped__, context, 'androidKeystore2Keys')


@artifact_processor
def androidKeystoreLegacyStore(context):
    _ROOTS.clear()
    return tables.carving.with_carving(_std.androidKeystoreLegacyStore.__wrapped__, context,
                                       'androidKeystoreLegacyStore')
