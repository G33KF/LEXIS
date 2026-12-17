"""LEXIS: siminfo.

The public scripts/artifacts/siminfo.py with lexis_artifacts/patches/siminfo.diff applied at run time
(lexis_common.extend): where the siminfo table has no mcc_string or mnc_string, MCC and MNC come from the older
integer mcc and mnc columns (an MNC's leading zero is lost there) instead of staying blank. When the patch no longer
applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'siminfo')
