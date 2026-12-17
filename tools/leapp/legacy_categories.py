"""The category each artifact had before ALEAPP/iLEAPP grouped them into 30 generic ones (upstream 6a0472fa), for the
reader: it files a case's artifacts by app as before, whatever categories the report carries.

python legacy_categories.py <old ALEAPP> <old iLEAPP> <new ALEAPP> <new iLEAPP> <output json>

Per core: tables {LAVA table name: category}, modules {module: category, when all its artifacts shared one} and
groups, the categories the new version has and the old one had not (an artifact the table does not know, filed under
one of them, is filed by the app its name starts with).
The apps LEXIS_ChatAppCategories filed under their own name (the standard module used 'Chats') keep that name.
"""
import ast
import json
import pathlib
import re
import sys

# module -> the app name the reader showed (LEXIS_ChatAppCategories filed them so; removed with this table)
APP_NAMES = {'aleapp': {'ZangiChats': 'Zangi', 'RandoChat': 'RandoChat', 'RomeoDatingApp': 'Romeo'},
             'ileapp': {'ZangiChats': 'Zangi', 'ZangiMessenger': 'Zangi'}}
# LAVA table -> app category of the keys only LEXIS copies declare: they carry the generic LEAPP-UPSTREAM category of
# their module (Task 104) and the reader still files them by app
LEXIS_TABLES = {
    'aleapp': {
        'accounts_ce_extras': 'Accounts', 'get_sessionmessages': 'Session Messenger',
        'get_wellbeing_apps': 'Digital Wellbeing', 'honor_gallery_interactions': 'HONOR',
        **{f'alltrails_{k}': 'AllTrails' for k in ('app_sessions', 'lifeline_messages', 'lifelines', 'lists',
                                                    'log_location_fixes', 'preferences', 'reviews', 'route_points')},
        **{f'textnow_{k}': 'Text Now' for k in ('blocked_contacts', 'caller_id', 'conversation_prefs', 'conversations',
                                                 'group_members')},
        **{f'wechat_{k}': 'WeChat' for k in ('calls', 'group_members', 'locations', 'moments', 'moments_reactions',
                                              'payments')}},
    'ileapp': {'ips_os_versions': 'iOS Diagnostic Reports', 'keychain_generic': 'Keychain', 'wechatmediafiles': 'WeChat',
               'wechatmoments': 'WeChat', 'wechatrecoveredmessages': 'WeChat'}}
# module -> app, for public modules added after the grouping (no old category): the reader files them by app like
# their peers (upstream 2026-12-10)
NEW_MODULES = {'aleapp': {'paytm': 'Paytm', 'phonepe': 'PhonePe', 'sessionMessages': 'Session Messenger'}, 'ileapp': {}}


def table_name(key):
    """lavafuncs.sanitize_sql_name: the LAVA table of an artifact key."""
    name = re.sub(r'\s+', '_', re.sub(r'[^\w\s]', '', key))
    if name and not name[0].isalpha() and name[0] != '_':
        name = '_' + name
    return name.lower()


def categories(core, apps):
    tables, modules, every = {}, {}, set()
    for path in sorted(pathlib.Path(core, 'scripts', 'artifacts').glob('*.py')):
        try:
            tree = ast.parse(path.read_text(encoding='utf-8'))
        except (SyntaxError, UnicodeDecodeError):
            continue
        for node in tree.body:
            if not (isinstance(node, ast.Assign) and getattr(node.targets[0], 'id', '') == '__artifacts_v2__'):
                continue
            try:
                block = ast.literal_eval(node.value)
            except ValueError:
                continue
            found = {apps.get(path.stem) or info['category'] for info in block.values()
                     if isinstance(info, dict) and info.get('category')}
            for key, info in block.items():
                if isinstance(info, dict) and info.get('category'):
                    every.add(info['category'])
                    tables.setdefault(table_name(key), apps.get(path.stem) or info['category'])
            if len(found) == 1:
                modules[path.stem] = found.pop()
    return {'tables': dict(sorted(tables.items())), 'modules': dict(sorted(modules.items())), 'every': every}


if __name__ == '__main__':
    old_aleapp, old_ileapp, new_aleapp, new_ileapp, out = (pathlib.Path(a) for a in sys.argv[1:6])
    data = {}
    for label, old, new in (('aleapp', old_aleapp, new_aleapp), ('ileapp', old_ileapp, new_ileapp)):
        data[label] = categories(old, APP_NAMES[label])
        data[label]['tables'] = dict(sorted({**LEXIS_TABLES[label], **data[label]['tables']}.items()))
        data[label]['modules'] = dict(sorted({**NEW_MODULES[label], **data[label]['modules']}.items()))
        data[label]['groups'] = sorted(categories(new, {})['every'] - data[label].pop('every'))
    out.write_text(json.dumps(data, indent=0, ensure_ascii=False) + '\n', encoding='utf-8', newline='\n')
    print({k: (len(v['tables']), len(v['modules']), v['groups']) for k, v in data.items()})
