# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
__artifacts_v2__ = {
    "lexisAppContainers": {
        "name": "Bundle ID by App Container",
        "description": "Identifier (MCMMetadataIdentifier) recorded in each container's metadata plist under "
                       "Containers/Data/Application and containers/Bundle/Application, with the container directory "
                       "name and path. Each file is named .com.apple.mobile_container_manager.metadata.plist",
        "author": "@G33KF, Claude",
        "creation_date": "2026-11-03",
        "last_update_date": "2026-11-03",
        "requirements": "none",
        "category": "Installed Apps",
        "notes": (
            "The Bundle ID column holds the MCMMetadataIdentifier value as stored; Directory GUID is the container "
            "folder the plist is in and Type the two folders above it. A plist that is not a dictionary gives no row. "
            "A container without the plist gives no row either, which is not evidence the container is missing. "
            "Shared/AppGroup and Data/PluginKitPlugin containers are listed by Bundle ID by AppGroup & PluginKit IDs. "
            "Measured on a real extraction: rows from Data/Application and Bundle/Application, "
            "none skipped, every plist with an identifier."
        ),
        "paths": (
            '*/Containers/Data/Application/*/.com.apple.mobile_container_manager.metadata.plist',
            '*/[Cc]ontainers/Bundle/Application/*/.com.apple.mobile_container_manager.metadata.plist'),
        "output_types": "standard",
        "artifact_icon": "package",
    }
}

import pathlib
from scripts.ilapfuncs import artifact_processor, get_plist_file_content


@artifact_processor
def lexisAppContainers(context):
    data_headers = ('Bundle ID', 'Type', 'Directory GUID', 'Path')
    data_list = []
    source_paths = set()
    for file_found in context.get_files_found():
        plist = get_plist_file_content(file_found)
        if not isinstance(plist, dict):
            continue
        source_paths.add(str(file_found))
        p = pathlib.Path(file_found)
        data_list.append((plist.get('MCMMetadataIdentifier', ''), f'{p.parents[2].name}/{p.parents[1].name}',
                          p.parent.name, context.get_relative_path(str(p.parent))))
    return data_headers, data_list, '\n'.join(sorted(source_paths))
_REV = '0bc7fbfd96405fa118b0'
