# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
"""LEXIS: the Android Bluetooth stack, system stores: bt_config.bak (the previous bt_config.conf, compared with the
current one section by section). Plain files, nothing is written. The GATT cache attributes are an extension of the
public Bluetooth GATT Databases (LEXIS_bluetoothGatt)."""
import datetime
import filecmp
import os
import re

from scripts.ilapfuncs import artifact_processor, logfunc

_AOSP12 = 'https://android.googlesource.com/platform/system/bt/+/a430f5183c9836302f19d793a13e3670b21cc489/'
_IMAGE = (' Only the public Android 12 image (Pixel 3, AOSP stack) was read; a vendor build may store these files '
          'differently. Identical copies of a file under a second root are reported once.')


def _entry(name, description, notes, paths, rows):
    return {'name': name, 'description': description, 'author': '@G33KF, Claude', 'creation_date': '2026-11-15',
            'last_update_date': '2026-12-14', 'requirements': 'none', 'category': 'Bluetooth Connections',
            'notes': notes + _IMAGE, 'paths': paths, 'output_types': 'standard', 'artifact_icon': 'bluetooth',
            'sample_data': {'public_android_12': f'Android 12 | {rows} rows'}}


__artifacts_v2__ = {
    'lexisBluetoothConfigBackup': _entry(
        'Bluetooth Config Backup - Devices',
        'Each section of bt_config.bak (the adapter, each device) with how it compares with bt_config.conf of the '
        'same folder: identical, differs (keys named) or absent from bt_config.conf',
        'AOSP writes the backup by renaming the current bt_config.conf to bt_config.bak just before it saves the new '
        'one (btif_config_write: rename(CONFIG_FILE_PATH, CONFIG_BACKUP_PATH) then config_save, ' + _AOSP12 +
        'btif/src/btif_config.cc), and opens the backup at start-up only when the main file fails its check '
        '(init: "using backup"); so the .bak is the file as it stood before the last write (tier 2). The public '
        'Bluetooth Connections (from LEXIS\'s proposal) lists the device sections of the .bak that bt_config.conf '
        'lacks or holds with another LinkKey, as device rows; this table is the comparison itself: every section, the '
        'Adapter and the identical ones included, with every key that differs named, and the .bak\'s own TimeCreated, '
        'FileSource and file times, none of which the public rows carry. '
        'One row per section of the .bak except Metrics (on this image 1 key, Salt256Bit, identical in both files; '
        'left out, its use not traced in the source). '
        'Compared with bt_config.conf: "identical" (same keys, same values), "differs" (Keys That Differ names the '
        'keys added, removed or changed, not their values) or "absent from bt_config.conf" (a section the current '
        'file no longer holds). Timestamp is the Timestamp key read as Unix seconds (upstream bluetoothConnections '
        'cites btif_storage.cc for time(NULL)); TimeCreated is kept as stored: AOSP formats it with localtime and '
        '"%Y-%m-%d %H:%M:%S", a zoneless local time (btif_config.cc init). FileSource is as stored (AOSP sets '
        '"Backup", "Legacy" or "Empty" when the main file did not load). The two file times are the modification '
        'times the seeker recorded (blank when it recorded none). The .conf compared is the one of the same folder, '
        'else the only one the extraction holds. Public Android 12 image: 1 .bak and 1 .conf, 8 sections and 99 '
        'keys each; 7 sections identical (Metrics among them), the Adapter section differs in 1 key (Name), none '
        'absent: 7 rows; Timestamp filled on 2 rows, FileSource "Empty" in both files (tier 1). On that Adapter '
        'row the .bak Name is a 66-character token of base64-alphabet characters with no space, not a readable name '
        '(the .conf holds a 7-character name with a space); its origin is not established and it is reported as '
        'stored, uninterpreted (tier 1). The '
        'differs and absent outcomes are exercised by the unit test only (tier 2). Link keys are reported as '
        'upstream reports them.',
        ('*/misc/bluedroid/bt_config.bak', '*/misc/bluedroid/bt_config.conf'), 7),
}

_MAC = re.compile(r'[0-9a-f]{2}(:[0-9a-f]{2}){5}$', re.I)


def _file_time(context, path):
    """The modification time the seeker recorded for path, as UTC; '' when it recorded none. As the public
    bluetoothGatt._file_times: the path as given, with Windows separators, or with or without the \\\\?\\ prefix, and
    times.modified before modification_date."""
    infos = getattr(context.get_seeker(), 'file_infos', None) or {}
    windows = str(path).replace('/', '\\')
    bare = windows.removeprefix('\\\\?\\')
    info = next((infos[name] for name in (str(path), windows, bare, '\\\\?\\' + bare) if name in infos), None)
    for when in (getattr(getattr(info, 'times', None), 'modified', None), getattr(info, 'modification_date', None)):
        if isinstance(when, datetime.datetime):
            return when if when.tzinfo else when.replace(tzinfo=datetime.timezone.utc)
        if isinstance(when, (int, float)) and 0 < when < float('inf'):
            return datetime.datetime.fromtimestamp(when, datetime.timezone.utc)
    return ''


def _distinct(paths):
    """paths without a file whose name and bytes equal one already kept (a second root holding the same file)."""
    kept = []
    for path in sorted(map(str, paths)):
        if os.path.isfile(path) and not any(os.path.basename(k) == os.path.basename(path)
                                            and filecmp.cmp(path, k, shallow=False) for k in kept):
            kept.append(path)
    return kept


def read_ini(path):
    """{section: {key: value}} of a bt_config file, in file order ('key = value' lines, as upstream reads them)."""
    sections, name = {}, None
    with open(path, 'r', encoding='utf-8', errors='replace') as handle:
        for line in handle:
            line = line.strip()
            if line.startswith('[') and line.endswith(']'):
                name = line[1:-1]
                sections.setdefault(name, {})
            elif ' = ' in line and name is not None:
                key, value = line.split(' = ', 1)
                sections[name][key.strip()] = value
    return sections


def compare(section, values, current):
    """(verdict, keys that differ) of one backup section against the current file's sections."""
    if current is None:
        return 'no bt_config.conf in the folder', ''
    if section not in current:
        return 'absent from bt_config.conf', ''
    other = current[section]
    keys = sorted(k for k in set(values) | set(other) if values.get(k) != other.get(k))
    return ('differs', ', '.join(keys)) if keys else ('identical', '')


def _seconds(value):
    try:
        return datetime.datetime.fromtimestamp(int(value), datetime.timezone.utc) if value else ''
    except (ValueError, OverflowError, OSError):
        return ''


@artifact_processor
def lexisBluetoothConfigBackup(context):  # pylint: disable=invalid-name
    files = list(map(str, context.get_files_found()))
    confs = _distinct(f for f in files if os.path.basename(f) == 'bt_config.conf')
    data_list, sources = [], []
    for path in _distinct(f for f in files if os.path.basename(f) == 'bt_config.bak'):
        conf = os.path.join(os.path.dirname(path), 'bt_config.conf')
        # the .conf of the same folder; else the only one the extraction holds
        conf = conf if os.path.isfile(conf) else (confs[0] if len(confs) == 1 else '')
        try:
            backup = read_ini(path)
            current = read_ini(conf) if conf else None
        except OSError as ex:
            logfunc(f'Bluetooth Config Backup: {path}: {ex}')
            continue
        sources += [p for p in (path, conf) if p]
        bak_time, conf_time = _file_time(context, path), _file_time(context, conf) if conf else ''
        for section, values in backup.items():
            if section == 'Metrics':
                continue
            verdict, keys = compare(section, values, current)
            data_list.append((_seconds(values.get('Timestamp')), section.upper() if _MAC.match(section) else section,
                              values.get('Name', ''), values.get('LinkKey', ''), verdict, keys,
                              values.get('TimeCreated', ''), values.get('FileSource', ''), bak_time, conf_time,
                              context.get_relative_path(path)))
    headers = (('Timestamp', 'datetime'), 'Section', 'Name', 'Link Key', 'Compared with bt_config.conf',
               'Keys That Differ', 'TimeCreated (local time, as stored)', 'FileSource (as stored)',
               ('bt_config.bak File Time (seeker)', 'datetime'), ('bt_config.conf File Time (seeker)', 'datetime'),
               'Source File')
    return headers, data_list, '\n'.join(sources)
_REV = 'fc531f0891fec42797a0'
