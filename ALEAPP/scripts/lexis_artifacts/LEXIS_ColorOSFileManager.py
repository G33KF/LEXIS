"""LEXIS: colorOSFileManager, and the File Manager's own privacy collection log.

The five ColorOS File Manager artifacts (Recent Files, File Open Times, Search History, File Labels, Recycle Bin) are
the public scripts/artifacts/colorOSFileManager.py with lexis_artifacts/patches/colorOSFileManager.diff applied at run
time (lexis_common.extend): the upstream columns first with their values, then Source File and, on the Recycle Bin,
Recycled File (the file at Recycle Path found in the extraction). Here each also gets the deleted records of its
database carved (lexis_carving.with_carving). When the patch no longer applies, the public module runs under its own
name. ColorOS File Manager - Privacy Collection Log (collect-privacy.db, which the public module does not read) is
LEXIS's own key."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
import glob
import os
import re
from scripts.ilapfuncs import check_in_media
# pylint: enable=unused-import
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'colorOSFileManager')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_colorosfm')

_RECYCLED_NOTE = (' LEXIS: Recycled File is the file at Recycle Path when that is a literal /storage/emulated/N/ path '
                  'found under media/N/ in the extraction; on the one extraction with rows none was found.')


def _carved(key):
    """The patched artifact key with the deleted records of its database carved."""
    run = getattr(base, key).__wrapped__
    database = 'interal_recycle.db' if key == 'coloros_fm_recycle_bin' else 'internal_filemanager.db'

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, database))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS: Source File names the database of each row; deleted records are '
                                        'carved and marked in Record Status (lexis_carving).')
    globals()[_key] = _carved(_key)
if 'coloros_fm_recycle_bin' in __artifacts_v2__:
    __artifacts_v2__['coloros_fm_recycle_bin']['notes'] += _RECYCLED_NOTE

__artifacts_v2__['coloros_fm_privacy_log'] = {
    'name': 'ColorOS File Manager - Privacy Collection Log',
    'description': "The File Manager's own record of the categories of personal data it collected and when",
    'author': '@G33KF, Claude', 'creation_date': '2026-11-04', 'last_update_date': '2026-12-07',
    'requirements': 'none', 'category': 'Cloud & Files',
    'notes': 'collect-privacy.db collect_privacy as stored: Time read as Unix milliseconds; Category as stored (video, '
             'image, document, compress, audio and apk data, installed app list seen); Content is the stored text, a '
             'number of one to three digits on the rows read, not interpreted. Each row shows the app was running at '
             'that time; a row is not tied to anything the user did. Real data (tier 1): rows read on every '
             "extraction. Each Android user's database is read once: the same file under /data/data and /data/user/0 "
             'is one. Deleted records are carved and marked in Record Status (lexis_carving). The meaning of the '
             'stored columns is taken from their names, no vendor source has been checked.',
    'paths': ('*/com.coloros.filemanager/databases/collect-privacy.db*',), 'output_types': 'standard',
    'artifact_icon': 'shield',
}

tables.table_artifact(globals(), 'coloros_fm_privacy_log', 'collect-privacy.db',
                      (('Time', 'datetime'), 'Category', 'Content', 'Row ID'),
                      'SELECT time, category, content, _id FROM collect_privacy ORDER BY time DESC',
                      lambda c, r: (tables.utc(r[0]),) + tuple(map(tables.blank, r[1:])), 'ColorOS File Manager')
