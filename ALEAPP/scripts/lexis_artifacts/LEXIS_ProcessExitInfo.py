"""LEXIS: processExitInfo.

The code is the public scripts/artifacts/processExitInfo.py with lexis_artifacts/patches/processExitInfo.diff applied
at run time (lexis_common.extend). Process Exit Info - Records and Process Exit Info - By Package are the public ones.
Records adds Unknown Fields after the public columns: a field number the published messages do not define, a known
field with another wire type, and fixed32 / fixed64 fields are counted there ("field N (wire W) xC") instead of being
dropped or making the file unreadable; the same fields of the outer messages go into the run log. A record found again
in a second copy of the file is reported once. When the patch no longer applies, the public module runs under its own
name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'processExitInfo')
