"""LEXIS: oplusDocumentsReader, and the recycle bin of the OPPO / OnePlus document viewer.

OPPO Documents - Recent Documents, File Operations and Reading Positions are the public
scripts/artifacts/oplusDocumentsReader.py with lexis_artifacts/patches/oplusDocumentsReader.diff applied at run time
(lexis_common.extend): the upstream columns first with their values, then Source File. Here each also gets the deleted
records of its database carved (lexis_carving.with_carving). When the patch no longer applies, the public module runs
under its own name. OPPO Documents - Recycle Bin (file-recycle.db, which the public module does not read) is LEXIS's
own key."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'oplusDocumentsReader')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_oplusdocs')


def _carved(key):
    """The patched artifact key with the deleted records of its database carved."""
    run = getattr(base, key).__wrapped__
    database = 'file-recent.db' if key == 'oplus_docs_recent' else 'oppo_office.db'

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, database))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS: Source File names the database of each row; deleted records are '
                                        'carved and marked in Record Status (lexis_carving).')
    globals()[_key] = _carved(_key)

__artifacts_v2__['oplus_docs_recycle_bin'] = {
    'name': 'OPPO Documents - Recycle Bin',
    'description': 'Documents deleted to the OPPO document viewer recycle bin: original path, size and when',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-04', 'last_update_date': '2026-12-14',
    'requirements': 'none', 'category': 'Cloud & Files',
    'notes': 'file-recycle.db recycle_files as stored; recycle_date and date_modify read with the unit taken from '
             'their magnitude. The table was empty on every extraction read; on one, deleted records were carved '
             '(tier 1: each with a recycle time, an original and a recycle path): rows that left the bin, whether '
             "restored or deleted for good is not established. Each Android user's database is read once: the same "
             'file under /data/data and /data/user/0 is one. Deleted records are carved and marked in Record Status '
             '(lexis_carving). The meaning of the stored columns is taken from their names; no vendor source has '
             'been checked.',
    'paths': ('*/andes.oplus.documentsreader/databases/file-recycle.db*',), 'output_types': 'standard',
    'artifact_icon': 'trash-2',
}

tables.table_artifact(globals(), 'oplus_docs_recycle_bin', 'file-recycle.db',
                      (('Recycled', 'datetime'), ('Modified', 'datetime'), 'Display Name', 'Extension', 'Folder',
                       'Size', 'Original Path', 'Recycle Path', 'Row ID'),
                      'SELECT recycle_date, date_modify, _display_name, file_ext, is_dir, _size, origin_path, '
                      'recycle_path, _id FROM recycle_files ORDER BY recycle_date DESC',
                      lambda c, r: (tables.utc(r[0], None), tables.utc(r[1], None)) + tuple(map(tables.blank, r[2:])),
                      'OPPO Documents')
