"""LEXIS: backupManager.

The code is the public scripts/artifacts/backupManager.py with lexis_artifacts/patches/backupManager.diff applied at run
time (lexis_common.extend): Backup Manager - Full Backup Schedule, Pending Journals, Ever Backed Up and Enabled State
are the public artifacts (upstream merged the LEXIS reading of these files); LEXIS reads a byte-identical copy of the
same file of the same user under a second root once, and adds a run-log line when fb-schedule holds bytes after its
entries. Upstream changes outside the LEXIS hunk reach it; when the patch no longer
applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'backupManager')
