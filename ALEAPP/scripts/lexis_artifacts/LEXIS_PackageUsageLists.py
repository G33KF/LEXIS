"""LEXIS: packageUsageLists.

The code is the public scripts/artifacts/packageUsageLists.py with lexis_artifacts/patches/packageUsageLists.diff
applied at run time (lexis_common.extend). Package Usage - Last Use by Reason, Dynamic Code Loading - Loaded Files and
Disk Stats - App Sizes at Last Query are the public ones, with Source File after the public columns (and Reason Index
(as stored) before it in Package Usage: the position of the time on the line, "none (version 0)" without the header).
A headerless package-usage.list is read line by line and a line with another count of times is logged and read by
position, where the platform stops; a package-dcl.list record the public pattern refuses (no loading package, an escape
the source rejects) is kept as stored and logged. The run log gives each file's modification time and the DCL file
records; a row another file already gave (another view of the same file) is reported once. When the patch no longer
applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'packageUsageLists')
