"""LEXIS: venmo, and the transaction searches of Venmo.

Venmo - Account, Payments, Comments, People and mParticle User Attributes are the public scripts/artifacts/venmo.py with
lexis_artifacts/patches/venmo.diff applied at run time (lexis_common.extend): the upstream columns first with their
values, then the LEXIS readings (Payments: Payment Created; People: User ID, Phones, E-mails, Address Book ID, Last
Accessed; mParticle: mParticle ID) and Source File. Here the database artifacts also get the deleted records of their
store carved (lexis_carving.with_carving). When the patch no longer applies, the public module runs under its own
name. Venmo - Transaction Searches (transaction_search_query, which the public module does not read) is LEXIS's own
key."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'venmo')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_venmo')

_NOTES = {
    'venmo_payments': ' LEXIS: Payment Created is date_created of story_blob, read as UTC like Payment Completed.',
    'venmo_people': (' LEXIS: User ID, Phones (as stored), E-mails (as stored), Address Book ID and Last Accessed (as '
                     'stored) are user_id, phones_list, emails_list, address_book_id and last_accessed_timestamp as '
                     'stored; the unit of last_accessed_timestamp is not established.'),
    'venmo_mparticle_attributes': ' LEXIS: mParticle ID is mp_id as stored.',
}


def _carved(key, store):
    """The patched artifact key with the deleted records of each store carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, store))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    if _key == 'venmo_account':  # Venmo.xml: not a database
        continue
    __artifacts_v2__[_key]['notes'] += _NOTES.get(_key, '') + (
        ' LEXIS: Source File names the database of each row; deleted records are carved and marked in Record Status '
        '(lexis_carving).')
    globals()[_key] = _carved(_key, 'mparticle.db' if _key == 'venmo_mparticle_attributes' else 'venmo.sqlite')

__artifacts_v2__['venmo_search_queries'] = {
    'name': 'Venmo - Transaction Searches',
    'description': 'Text searched in the Venmo transaction search, with its stored position',
    'author': '@G33KF, Claude', 'creation_date': '2026-11-14', 'last_update_date': '2026-12-14',
    'requirements': 'none', 'category': 'Finance & Payments',
    'notes': 'One row per venmo.sqlite transaction_search_query record (position, query); no time is stored. The '
             'table was empty on the tested image (checked absence; tier 3 for the decoding of a row). Each Android '
             "user's database is read once; deleted records are carved and marked in Record Status (lexis_carving).",
    'paths': ('*/com.venmo/databases/venmo.sqlite*',), 'output_types': 'standard', 'artifact_icon': 'search',
    'sample_data': {'public_android_12': 'Android 12 | 0 rows'},
}

tables.table_artifact(globals(), 'venmo_search_queries', 'venmo.sqlite', ('Position', 'Query'),
                      'SELECT position, query FROM transaction_search_query',
                      lambda c, r: tuple(map(tables.blank, r)), 'Venmo')
