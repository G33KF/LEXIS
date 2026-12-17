"""LEXIS: networkPolicy.

The code is the public scripts/artifacts/networkPolicy.py with lexis_artifacts/patches/networkPolicy.diff applied at
run time (lexis_common.extend). Network Policy - Settings, Network Policies and App Policies are the public ones, with
File Time (modified, UTC) after the public columns; Settings adds the elements the source does not name, Network
Policies adds Cycle Day, Cycle Timezone and Last Snooze (-1 named CYCLE_NONE / SNOOZE_NEVER), App Policies adds the
app-policy elements of older versions and an Element column. Network Policy - Whitelist Entries (uids named from
packages.xml) and Network Policy - Subscription Plans (one row per plan) are LEXIS artifacts. A second copy of the file
with identical bytes is read once. When the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'networkPolicy')
