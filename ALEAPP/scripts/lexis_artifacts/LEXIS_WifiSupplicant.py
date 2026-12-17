"""LEXIS: wifiSupplicant.

The code is the public scripts/artifacts/wifiSupplicant.py with lexis_artifacts/patches/wifiSupplicant.diff applied at
run time (lexis_common.extend). Wi-Fi Direct - Device Identity is the public artifact with its rows as upstream gives
them; LEXIS adds every other global setting and blob block, reads wpa_supplicant.conf beside p2p_supplicant.conf and
both files in /data/misc/wifi of older versions, and reads a byte-identical copy once. Wi-Fi Supplicant - Networks (the
network blocks), which the public module does not read, is LEXIS's own key in the same patch. When the patch no longer
applies, the public module runs under its own name and Networks is not reported (the run log says so)."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'wifiSupplicant')
