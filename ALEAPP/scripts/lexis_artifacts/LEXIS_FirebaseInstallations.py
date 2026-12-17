"""LEXIS: firebaseInstallations.

The public scripts/artifacts/firebaseInstallations.py with lexis_artifacts/patches/firebaseInstallations.diff applied
at run time (lexis_common.extend): Firebase Installations adds Auth Token and Refresh Token (the AuthToken and
RefreshToken values of the file, as stored) and Source File (the file's path in the extraction) after the public
columns, and takes Package also from a file kept in the app's no_backup folder. When the patch no longer applies, the
public module runs under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'firebaseInstallations')
