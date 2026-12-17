"""LEXIS: bluetoothGatt.

The code is the public scripts/artifacts/bluetoothGatt.py with lexis_artifacts/patches/bluetoothGatt.diff applied at
run time (lexis_common.extend): Bluetooth GATT Databases is the public one, and Bluetooth GATT Cache - Attributes
(lexisBluetoothGattCache) reads the same files and databases with one row per stored attribute. Upstream changes outside
the LEXIS hunks reach it; when the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'bluetoothGatt')
