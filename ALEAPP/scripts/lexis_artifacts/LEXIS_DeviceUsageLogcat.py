"""LEXIS: deviceUsageLogcat.

Device Usage - Logcat Events and Device Usage - Screen Sessions (logcat) are the public
scripts/artifacts/deviceUsageLogcat.py with lexis_artifacts/patches/deviceUsageLogcat.diff applied at run time
(lexis_common.extend): the same columns and rules, and the logs of bug reports and extra/logcat.txt read as well. When
the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'deviceUsageLogcat')

for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (
        " LEXIS: also read are the EVENT LOG and SYSTEM LOG sections of bug reports (dumpstate.txt, bugreport-*.txt, "
        "bugreport-*.zip, bugreports/bugreport-*.tmp, log/*dumpState*.zip, log/dumpstate_*.zip; a line repeated by "
        "the report's second run once), with the year from the bug report time (the latest year that does not put "
        "the line more than a day after it) and Time (UTC) from the report's own persist.sys.timezone, which counts "
        "with those of persistent_properties; and extra/logcat.txt, whose recognised lines are rows here while the "
        "ALEX Live - Logcat artifact lists every line. Bug reports: synthetic tests only (tier 3).")
