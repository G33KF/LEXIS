# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
__artifacts_v2__ = {
    "honorVideoEditorProjects": {
        "name": "HONOR - Video Editor Projects",
        "description": "Projects of the HONOR (and Huawei) Video Editor: when each was created and last saved, "
                       "the file it was exported to, its cover and the source videos it was edited from",
        "author": "@G33KF, Claude",
        "creation_date": "2026-11-03",
        "last_update_date": "2026-11-03",
        "requirements": "none",
        "category": "HONOR",
        "notes": "A JSON file under a folder whose path contains videoeditor is a project only when it is a "
                 "dictionary with dataModel and createTime or exportUri; any other JSON there gives no row. "
                 "The fields read are those of the examiner's own project reader: createTime, updateTime, "
                 "dataModel.coverFilePath, exportUri and dataModel.editMaterials.videos (id, path, reverse_path, "
                 "lastModifiedTime). Times are read as Unix milliseconds, as that reader does, and reported in "
                 "UTC; no vendor source for the unit has been checked. One row per source video, one row for a "
                 "project with none. Exported File and Source Path are as recorded; only a literal "
                 "/storage/emulated/N/ path is looked up in the extraction under media/N/ and shown as media, "
                 "a content:// URI stays as recorded with no media. No extraction holding a project has been "
                 "read (tier 3): on the one HONOR extraction available the app is installed with empty data "
                 "folders, which gives no row and is not evidence that no video was edited.",
        "paths": ('*videoeditor*/*.json',),
        "output_types": "standard",
        "artifact_icon": "film",
    }
}

import glob
import json
import os
import re

from scripts.ilapfuncs import artifact_processor, check_in_media, convert_unix_ts_to_utc, logfunc

STORAGE = re.compile(r'^/storage/emulated/(\d+)/(.+)$')


def _utc(ms):
    try:
        return convert_unix_ts_to_utc(int(ms) / 1000) if ms else ''
    except (TypeError, ValueError, OverflowError, OSError):
        return ''


def _project(path):
    """The project dictionary of a file, or None when the file is not a Video Editor project."""
    try:
        with open(path, 'r', encoding='utf-8') as f:
            data = json.load(f)
    except (OSError, UnicodeDecodeError, json.JSONDecodeError):
        return None
    if isinstance(data, dict) and isinstance(data.get('dataModel'), dict) and (data.get('createTime') or data.get('exportUri')):
        return data
    return None


def _media(context, recorded):
    """A literal /storage/emulated/N/ path looked up under media/N/ in the extraction and checked in; '' otherwise."""
    m = STORAGE.match(str(recorded or ''))
    if not m:
        return ''
    found = context.get_seeker().search(f'*/media/{m.group(1)}/{glob.escape(m.group(2))}')
    found = [f for f in found if os.path.isfile(f)]
    if not found:
        return ''
    return check_in_media(found[0], os.path.basename(found[0])) or ''


@artifact_processor
def honorVideoEditorProjects(context):
    data_headers = (('Project Created', 'datetime'), ('Project Updated', 'datetime'), 'Exported File (as recorded)',
                    ('Exported Video', 'media'), 'Cover Path (as recorded)', 'Source ID', 'Source Path',
                    'Reverse Path', ('Source Last Modified', 'datetime'), ('Source Video', 'media'), 'Project File')
    data_list = []
    sources = []
    for file_found in context.get_files_found():
        file_found = str(file_found)
        project = _project(file_found)
        if project is None:
            continue
        sources.append(file_found)
        model = project['dataModel']
        materials = model.get('editMaterials')
        videos = [v for v in (materials.get('videos') or []) if isinstance(v, dict)] if isinstance(materials, dict) else []
        export = project.get('exportUri') or ''
        head = (_utc(project.get('createTime')), _utc(project.get('updateTime')), str(export), _media(context, export),
                str(model.get('coverFilePath') or ''))
        relative = context.get_relative_path(file_found)
        for v in videos or [{}]:
            data_list.append(head + (str(v.get('id') or ''), str(v.get('path') or ''), str(v.get('reverse_path') or ''),
                                     _utc(v.get('lastModifiedTime')), _media(context, v.get('path')), relative))
    if context.get_files_found() and not sources:
        logfunc('HONOR Video Editor: no JSON file under a videoeditor folder is a project')
    return data_headers, data_list, '\n'.join(sources)
_REV = '6906356acff895011c00'
