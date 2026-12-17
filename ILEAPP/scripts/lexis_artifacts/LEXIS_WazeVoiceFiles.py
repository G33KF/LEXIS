# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: the Waze voice prompt cache of iOS (Documents/VoiceFilesDataModel.sqlite), a Core Data store that the
upstream waze.py does not read (its waze_tts reads Library/Caches/tts/tts.db). Nothing is written."""
import pathlib
import sqlite3

from scripts.ilapfuncs import artifact_processor, convert_cocoa_core_data_ts_to_utc, get_plist_file_content, \
    logfunc, open_sqlite_db_readonly

METADATA_PLIST = '.com.apple.mobile_container_manager.metadata.plist'

__artifacts_v2__ = {
    'lexisWazeVoiceFiles': {
        'name': 'Waze - Cached Voice Prompts (VoiceFilesDataModel)',
        'description': 'Text prompts Waze keeps with their audio, from '
                       'Documents/VoiceFilesDataModel.sqlite',
        'author': '@G33KF, Claude',
        'creation_date': '2026-12-09',
        'last_update_date': '2026-12-09',
        'requirements': 'none',
        'category': 'Locations & Maps',
        'notes': 'One row per ZSTOREDVOICEFILE row. Updated is ZUPDATETIME read as Cocoa time; whether it is the time '
                 'the prompt was downloaded or last used is not established, so it is shown as stored. Text, Voice '
                 'File URL and Voice ID are shown as stored. Audio Size is the length in bytes of ZDATA, the cached '
                 'audio, which is not decoded. A row shows the cache held that prompt; the store does not say that '
                 'the user was navigating, which route, or when the prompt was spoken. Only a store whose data '
                 'container metadata plist records MCMMetadataIdentifier com.waze.iphone is read. '
                 'Seen on a private sample.',
        'paths': ('*/mobile/Containers/Data/Application/*/Documents/VoiceFilesDataModel.sqlite*',
                  '*/mobile/Containers/Data/Application/*/.com.apple.mobile_container_manager.metadata.plist'),
        'output_types': 'standard',
        'artifact_icon': 'volume-2',
    }
}


@artifact_processor
def lexisWazeVoiceFiles(context):  # pylint: disable=invalid-name
    files = [str(path) for path in context.get_files_found()]
    waze_containers = set()
    for path in files:
        if path.endswith(METADATA_PLIST):
            plist = get_plist_file_content(path)
            if isinstance(plist, dict) and plist.get('MCMMetadataIdentifier') == 'com.waze.iphone':
                waze_containers.add(pathlib.Path(path).parent)
    rows, sources = [], []
    for path in files:
        if not path.endswith('VoiceFilesDataModel.sqlite') or pathlib.Path(path).parents[1] not in waze_containers:
            continue
        try:
            db = open_sqlite_db_readonly(path)
            try:
                found = db.execute('SELECT Z_PK, ZUPDATETIME, ZTEXT, ZVOICEFILEURL, ZVOICEID, length(ZDATA) '
                                   'FROM ZSTOREDVOICEFILE ORDER BY ZUPDATETIME, Z_PK').fetchall()
            finally:
                db.close()
        except sqlite3.Error as error:
            logfunc(f'Waze voice files not read ({type(error).__name__}: {error})')
            continue
        for pk, updated, text, url, voice, size in found:
            rows.append((convert_cocoa_core_data_ts_to_utc(updated) if updated else '', text or '', url or '',
                         voice or '', '' if size is None else size, f'ZSTOREDVOICEFILE (Z_PK: {pk})'))
        sources.append(str(path))
    return ((('Updated', 'datetime'), 'Text', 'Voice File URL', 'Voice ID', 'Audio Size', 'Location'), rows,
            '\n'.join(sources))
_REV = 'c5883256f37ee2b387e3'
