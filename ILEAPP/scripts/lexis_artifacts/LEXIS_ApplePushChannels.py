# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
__artifacts_v2__ = {
    "apsPushChannels": {
        "name": "Apple Push Channels",
        "description": "Push channels apsd keeps subscribed (aps.db): the topic of the app or service and when the "
                       "channel last checkpointed",
        "author": "@G33KF, Claude",
        "creation_date": "2026-11-16",
        "last_update_date": "2026-12-14",
        "requirements": "none",
        "category": "Apple Push Service",
        "notes": (
            "Reads channel of Library/ApplePushService/aps.db. Checkpoint is checkpoint, Unix nanoseconds "
            "converted to UTC. Topic is the bundle identifier or service topic the channel delivers to. "
            "Environment and Token Name are reported as stored. A channel proves a subscription, not a push. "
            "The incoming pushes of the same store are apsIncomingPushes (LEXIS_ApplePush)."
        ),
        "sample_data": {
            "public iOS 17 FFS": "iOS 17.3 | 47 rows",
        },
        "paths": ("*/mobile/Library/ApplePushService/aps.db*",),
        "output_types": "standard",
        "artifact_icon": "radio",
    },
}

from scripts.ilapfuncs import artifact_processor, convert_unix_ts_to_utc
from scripts.lexis_artifacts.lexis_ios import query


@artifact_processor
def apsPushChannels(context):
    headers = (('Checkpoint', 'datetime'), 'Topic', 'Channel ID', 'Environment', 'Token Name', 'Source File')
    rows, stores = [], [str(f) for f in context.get_files_found() if str(f).endswith('aps.db')]
    for path in stores:
        source = context.get_relative_path(path)
        for when, topic, channel, env, token in query(path, 'channel', '''
                SELECT checkpoint, channel_topic, channel_id, environment, token_name FROM channel'''):
            rows.append((convert_unix_ts_to_utc(when) or None, topic, channel, env, token, source))
    return headers, rows, '\n'.join(stores)
_REV = '670cd639985d24f77802'
