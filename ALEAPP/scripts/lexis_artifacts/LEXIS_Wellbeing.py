"""LEXIS: wellbeing.

The public scripts/artifacts/wellbeing.py with lexis_artifacts/patches/wellbeing.diff applied at run time
(lexis_common.extend). Digital Wellbeing - App Settings keeps the upstream columns and values and lists every package
of app_config, also those with no app timer, warning or suspension (upstream lists only those with one); an App
Timer that is not a number is shown as stored, and a warning time out of range is left blank instead of stopping
the artifact (the events artifacts share that conversion). When the patch no longer applies, the public module runs
under its own name."""
from scripts.lexis_artifacts.lexis_common import extend

__artifacts_v2__ = {}
base = extend(globals(), 'wellbeing')

if 'get_wellbeing_apps' in __artifacts_v2__:  # empty when the patch no longer applies
    __artifacts_v2__['get_wellbeing_apps']['notes'] += (
        ' LEXIS: every package of the apps table is listed, also those with none of the three values, so the rows '
        'are the packages Digital Wellbeing knows; an App Timer that is not a number is shown as stored and a Last '
        'Timer Warning out of range is blank.')
