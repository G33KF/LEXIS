"""LEXIS: androidBrowser, and the HeyTap browser store no public module reads.

Android Browser - History, Bookmarks and Search Terms are the public scripts/artifacts/androidBrowser.py (which reads
browser2.db of com.android.browser and of com.heytap.browser, the OPPO / OnePlus / realme browser) with
lexis_artifacts/patches/androidBrowser.diff applied at run time (lexis_common.extend): the history type and
iflow_source columns and the bookmark parent id after the public columns. Here each also gets the deleted records of
browser2.db carved (lexis_carving.with_carving). When the patch no longer applies, the public module runs under its
own name. LEXIS's own key: the HeyTap quicksearch_history table."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'androidBrowser')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_heytap')


def _carved(key):
    """The patched artifact key with the deleted records of each browser2.db carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, 'browser2.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    globals()[_key] = _carved(_key)

__artifacts_v2__['heytap_browser_quick_searches'] = {
    'name': 'HeyTap Browser - Quick Search History',
    'description': 'Keywords typed in the HeyTap browser quick search, with when and the address',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-04', 'last_update_date': '2026-12-14',
    'requirements': 'none', 'category': 'Browsers',
    'notes': 'quicksearch_history of browser2.db (com.heytap.browser) as stored; time read as Unix milliseconds. '
             'Keyword Type and Category are the stored codes, not named. Each Android user\'s database is read once: '
             'the same file under /data/data and /data/user/0 is one. Deleted records are carved and marked in '
             'Record Status (lexis_carving). No HeyTap source has been checked. Real data (tier 1): the table was '
             'absent (logged, no rows) or empty on every extraction read.',
    'paths': ('*/com.heytap.browser/databases/browser2.db*',), 'output_types': 'standard', 'artifact_icon': 'search'}
tables.table_artifact(globals(), 'heytap_browser_quick_searches', 'browser2.db',
                      (('Searched', 'datetime'), 'Keyword', 'Keyword Type', 'URL', 'Source', 'Category', 'Row ID'),
                      'SELECT time, keyword, keyword_type, url, source, category, _id FROM quicksearch_history '
                      'ORDER BY time DESC',
                      lambda c, r: (tables.utc(r[0]),) + tuple(map(tables.blank, r[1:])), 'HeyTap Browser')
