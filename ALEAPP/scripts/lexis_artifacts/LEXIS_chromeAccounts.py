"""LEXIS: chromeAccounts.

The code is the public scripts/artifacts/chromeAccounts.py with lexis_artifacts/patches/chromeAccounts.diff applied at
run time (lexis_common.extend): Chrome Accounts also reads the Preferences of Samsung Internet (app_sbrowser), the
Android System WebView (app_webview) and Opera (app_opera). Upstream changes outside the LEXIS hunks reach it; when the
patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'chromeAccounts')
