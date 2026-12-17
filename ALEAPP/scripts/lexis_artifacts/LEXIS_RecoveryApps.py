"""LEXIS: recoveryApps.

The public scripts/artifacts/recoveryApps.py with lexis_artifacts/patches/recoveryApps.diff applied at run time
(lexis_common.extend): Recovery Apps - Captured Messages reads the five open-source formats exactly, as upstream, and
LEXIS adds eighteen "recover deleted messages" and notification log apps with no published schema (_CLOSED): their
SQLite tables, and the other tables of the five apps, are read by a heuristic and marked "Heuristic: <table>" in
Method. Columns and values are the upstream ones. When the patch no longer applies, the public module runs under its
own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'recoveryApps')

if 'get_recoveryAppsMessages' in __artifacts_v2__:  # empty when the patch no longer applies
    _info = __artifacts_v2__['get_recoveryAppsMessages']
    _globs = (f'*/{p}/{d}/*' for p in getattr(base, '_PACKAGES') for d in ('databases', 'files', 'shared_prefs'))
    _info['paths'] = tuple(_info['paths']) + tuple(g for g in _globs if g not in _info['paths'])
    _info['notes'] += (
        ' LEXIS: also read are the stores of other "recover deleted messages" and notification log apps (Play Store '
        'package ids found by a search on 2026-10-22, unverified against an install), whose schema is not public, '
        'and the tables of the five apps other than the one read exactly. A SQLite table there with a text column '
        'and a title column (names such as message, text or body, and title, user or sender) is read as captured '
        'notifications: Method "Heuristic" names the table and the two columns, Sender is blank, and the package, '
        'time and deleted flag come from a column so named when the table has one. WAMR (com.drilens.wamr) is not '
        'read here: the WAMR artifacts read its databases exactly. The heuristic is verified on synthetic data only.')
