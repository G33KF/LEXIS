"""LEXIS: deviceAdmins.

The code is the public scripts/artifacts/deviceAdmins.py with lexis_artifacts/patches/deviceAdmins.diff applied at run
time (lexis_common.extend): Device Administrators and Profile Owners is the public artifact, and LEXIS adds the device
owner and the profile owners recorded in /data/system/device_owner_2.xml, which the public module does not read.
Upstream changes outside the LEXIS hunks reach it; when the patch no longer applies, the public module runs under its
own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'deviceAdmins')
