"""LEXIS: updateEngine.

The code is the public scripts/artifacts/updateEngine.py with lexis_artifacts/patches/updateEngine.diff applied at run
time (lexis_common.extend): Update Engine - Preferences, Log and Log Files are the public artifacts (upstream merged the
LEXIS reading of these files); LEXIS reads a byte-identical copy of a file under a second root once and adds to Log
Files, after the public columns, File Time minus Last Line Time.
Upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the public module runs under its
own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'updateEngine')
