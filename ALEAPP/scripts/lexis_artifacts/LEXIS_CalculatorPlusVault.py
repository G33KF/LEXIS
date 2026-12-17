"""LEXIS: calculatorPlusVault.

The code is the public scripts/artifacts/calculatorPlusVault.py with lexis_artifacts/patches/calculatorPlusVault.diff
applied at run time (lexis_common.extend): Hidden Photos and Vault PIN are the public ones with what LEXIS adds (the
decrypted copies under decrypted/calculator_plus as Decrypted File, Vault Folder, the cal.db join on any column naming
a stored GUID, the .vault/password PIN file of older builds, the Source of each PIN row), and Calculator+ (eztools) -
Hidden Videos (calculatorplus_videos), dropped from the upstream proposal at the owner's request, is kept here. When the
patch no longer applies, the public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'calculatorPlusVault')
