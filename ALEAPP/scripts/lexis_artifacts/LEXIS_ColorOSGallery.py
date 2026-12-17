"""LEXIS: colorOSGallery, and the gallery's search history.

The three ColorOS Gallery artifacts (Media, Face Groups, Memories) are the public scripts/artifacts/colorOSGallery.py with
lexis_artifacts/patches/colorOSGallery.diff applied at run time (lexis_common.extend): the upstream columns first with
their values, then on Media Locked (the media_id is in locked_pictures), then Source File. Here each also gets the
deleted records of its database carved (lexis_carving.with_carving). When the patch no longer applies, the public
module runs under its own name. ColorOS Gallery - Search History (search_history, which the public module does not
read) is LEXIS's own key."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'colorOSGallery')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_gallery')

_LOCKED_NOTE = (' LEXIS: Locked is yes when the media_id is in locked_pictures, empty when it is not or the table is '
                'absent (older versions). Real data (tier 1): none locked on the rows read.')


def _carved(key):
    """The patched artifact key with the deleted records of its database carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'gallery.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS: Source File names the database of each row; deleted records are '
                                        'carved and marked in Record Status (lexis_carving).')
    globals()[_key] = _carved(_key)
if 'coloros_gallery_media' in __artifacts_v2__:
    __artifacts_v2__['coloros_gallery_media']['notes'] += _LOCKED_NOTE

__artifacts_v2__['coloros_gallery_search_history'] = {
    'name': 'ColorOS Gallery - Search History', 'description': 'Searches typed in the gallery, with when',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-04', 'last_update_date': '2026-12-14',
    'requirements': 'none', 'category': 'Photos & Media',
    'notes': 'search_history as stored; date read as Unix milliseconds. Real data (tier 1): the table was empty, and no '
             "deleted record carved, on every extraction read. Each Android user's database is read once: the same "
             'file under /data/data and /data/user/0 is one. Deleted records are carved and marked in Record Status '
             '(lexis_carving). The meaning of the stored columns is taken from their names; no vendor source has been '
             'checked.',
    'paths': ('*/com.coloros.gallery3d/databases/gallery.db*',), 'output_types': 'standard', 'artifact_icon': 'search',
}

tables.table_artifact(globals(), 'coloros_gallery_search_history', 'gallery.db',
                      (('Searched', 'datetime'), 'Query', 'Shown As', 'Row ID'),
                      'SELECT date, query, display1, _id FROM search_history ORDER BY date DESC',
                      lambda c, r: (tables.utc(r[0]),) + tuple(map(tables.blank, r[1:])), 'ColorOS Gallery')
