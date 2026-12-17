"""LEXIS: honorMediaLibrary, HONOR - Media Library (Gallery) and HONOR - Gallery Photo Interactions.

The code is the public scripts/artifacts/honorMediaLibrary.py with lexis_artifacts/patches/honorMediaLibrary.diff
applied at run time (lexis_common.extend): HONOR - Media Library (Gallery) adds Delete Package, Delete App Name and
Row ID, HONOR - Gallery Photo Interactions adds Row ID, after the public columns. Here both also get their deleted
records carved (lexis_carving.with_carving). Upstream changes outside the LEXIS hunks reach it; when the patch no
longer applies, the public module runs under its own name."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'honorMediaLibrary')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_honor_media')


def _carved(key):
    """The patched artifact key with the deleted records of each gallery database carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, base.GALLERY_DATABASES))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += ' Deleted records are carved and marked in Record Status (lexis_carving).'
    globals()[_key] = _carved(_key)
