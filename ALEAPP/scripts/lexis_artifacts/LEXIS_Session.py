"""LEXIS: sessionMessages.

The public scripts/artifacts/sessionMessages.py with lexis_artifacts/patches/sessionMessages.diff applied at run time
(lexis_common.extend): Session - Messages adds Source File, the path in the extraction of the database each message
was read from, after the public columns. When the patch no longer applies, the public module runs under its own
name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'sessionMessages')
