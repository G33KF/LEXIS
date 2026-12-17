"""LEXIS: packageManagerLogs.

The code is the public scripts/artifacts/packageManagerLogs.py with lexis_artifacts/patches/packageManagerLogs.diff
applied at run time (lexis_common.extend). Package Manager - Critical Log and Package Watchdog - Monitored Packages are
the public ones. The critical log adds Lines (the file lines of the entry) after the public columns and logs, per file,
the input lines, the rows and the blank lines not kept. The watchdog adds File Time (modified, UTC), Version and Other
(as stored) after the public columns: an attribute or element the source does not name is kept there, as a row of its
own under the root or an observer, in the row of its package otherwise; a file with another root is read on and the
root kept in Other. A second copy of a file with identical bytes is read once. When the patch no longer applies, the
public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'packageManagerLogs')
