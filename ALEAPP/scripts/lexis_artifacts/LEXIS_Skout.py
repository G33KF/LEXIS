"""LEXIS: skout.

The public scripts/artifacts/skout.py runs unchanged: upstream merged the LEXIS reading (sender and recipient ids and
names, the media fields, Message ID / Last Message ID, a 0 time left empty, columns an older version lacks read as
NULL, one read per Android user, Source File). LEXIS adds the deleted records of skoutDatabase, carved
(lexis_carving.with_carving) and marked in Record Status, under the same keys."""
import copy

from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, load, load_base

base = load_base('skout', 'lexis_skout_base')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_skout')
__artifacts_v2__ = {}


def _carved(key):
    """The public artifact key with the deleted records of each skoutDatabase carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'skoutDatabase'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key, _info in base.__artifacts_v2__.items():
    _info = copy.deepcopy(_info)
    _info['notes'] = ((_info.get('notes') or '') + ' LEXIS: deleted records of skoutDatabase are carved and marked in '
                      'Record Status (lexis_carving). ' + tables.carving.KNOWN_LIMIT)
    _info['author'] = ', '.join(dict.fromkeys(a.strip() for a in f"{_info.get('author', '')}, @G33KF, Claude".split(',')
                                              if a.strip()))
    __artifacts_v2__[_key] = _info
    globals()[_key] = _carved(_key)
