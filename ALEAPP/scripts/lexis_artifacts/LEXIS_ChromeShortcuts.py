"""LEXIS: chromeShortcuts.

The code is the public scripts/artifacts/chromeShortcuts.py with lexis_artifacts/patches/chromeShortcuts.diff applied
at run time (lexis_common.extend): Chromium - Omnibox Shortcuts also reads the Shortcuts databases of Samsung Internet
(app_sbrowser), Opera (app_opera) and the Android System WebView (app_webview). Upstream changes outside the LEXIS hunks
reach it; when the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'chromeShortcuts')
