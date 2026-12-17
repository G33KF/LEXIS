"""LEXIS: iosDiagnosticReports.

The code is the public scripts/artifacts/iosDiagnosticReports.py with lexis_artifacts/patches/iosDiagnosticReports.diff applied at run time
(lexis_common.extend): upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the
public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'iosDiagnosticReports')
