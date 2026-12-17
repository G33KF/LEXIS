"""WebKit Intelligent Tracking Prevention domain statistics and relationships.

The code is the public scripts/artifacts/webkitResourceLoadStatistics.py with lexis_artifacts/patches/webkitResourceLoadStatistics.diff applied at run time
(lexis_common.extend): upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the
public module runs under its own name."""
# Imports the patch adds, named here so the PyInstaller build bundles them (packaging/build.py).
# pylint: disable=unused-import
import plistlib
# pylint: enable=unused-import
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'webkitResourceLoadStatistics')
