"""LEXIS: googleWalletTapAndPay.

The six Google Wallet artifacts (Payment Methods Cache, Synced Payment Cards, Transactions and Taps, Stored Value
Transactions, Smart Tap History, Passes) are the public scripts/artifacts/googleWalletTapAndPay.py with
lexis_artifacts/patches/googleWalletTapAndPay.diff applied at run time (lexis_common.extend): the upstream columns first
with their values, then Source File. Here each also gets the deleted records of its database carved
(lexis_carving.with_carving). When the patch no longer applies, the public module runs under its own name."""
from scripts.ilapfuncs import artifact_processor
from scripts.lexis_artifacts.lexis_common import HERE, extend, load

__artifacts_v2__ = {}
base = extend(globals(), 'googleWalletTapAndPay')
tables = load(HERE / 'lexis_tables.py', 'lexis_tables_helper_google_wallet')


def _carved(key):
    """The patched artifact key with the deleted records of its database carved."""
    run = getattr(base, key).__wrapped__

    def artifact(context):
        return tables.carving.with_carving(run, context, key, tables.stores(context, '*_tapandpay.db'))
    artifact.__name__ = artifact.__qualname__ = key
    return artifact_processor(artifact)


for _key in list(__artifacts_v2__):  # empty when the patch no longer applies
    __artifacts_v2__[_key]['notes'] += (' LEXIS: Source File names the database of each row; deleted records are '
                                        'carved and marked in Record Status (lexis_carving).')
    globals()[_key] = _carved(_key)
