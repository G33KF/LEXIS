"""LEXIS: qcrilRadio.

The code is the public scripts/artifacts/qcrilRadio.py with lexis_artifacts/patches/qcrilRadio.diff applied at run time
(lexis_common.extend). Qualcomm RIL - Manual Provisioning and Radio - ICCID File are the public ones. Manual
Provisioning adds Database File and In qcril_prebuilt.db (whether the shipped copy holds the same row) after the public
columns, and takes qcril_backup.db from elsewhere when the folder of qcril.db lacks it and the extraction holds only one;
ICCID File adds File Time (seeker). A second copy with identical bytes is read once. Qualcomm RIL - MBN ICCID
Exceptions, MBN IMSI Exceptions, Operator Types and Properties are LEXIS artifacts over the other tables of qcril.db
the device writes. When the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'qcrilRadio')
