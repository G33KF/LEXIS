"""LEXIS: googleMapsGmm.

The public scripts/artifacts/googleMapsGmm.py with lexis_artifacts/patches/googleMapsGmm.diff applied at run time
(lexis_common.extend). Upstream now reads each /dir/ URL with its own length, every /dir/ of a record, with Java
block-data headers removed, and the destination from the last /dir/ path pair (our PR #2302); Google Maps Directions
keeps those public columns and values and adds Via, Copies, Row IDs, URL Reading and Source File. Google Maps Label
Places is the public code unchanged. When the patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'googleMapsGmm')
