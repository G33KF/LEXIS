"""LEXIS: appOpsHistoryXml.

The public scripts/artifacts/appOpsHistoryXml.py with lexis_artifacts/patches/appOpsHistoryXml.diff applied at run
time (lexis_common.extend): the Android 10 layout, op elements directly under pkg with no ftr level, is read with a
blank Attribution Tag, and SDK level 29 or Android 10 names op codes below 90 only (its _NUM_OP). When the patch no
longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'appOpsHistoryXml')
