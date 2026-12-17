# LEXIS module (c) gk-forensics: free use as provided; its code may not be reused in other software - see LICENSE
__artifacts_v2__ = {
    "health_other_samples": {
        "name": "Health - Other Samples",
        "description": "Samples of healthdb_secure.sqlite that no Health artifact of health.py lists, "
                       "each with the reason it is not listed there",
        "author": "@G33KF, Claude",
        "creation_date": "2026-11-03",
        "last_update_date": "2026-11-03",
        "requirements": "none",
        "category": "Health",
        "notes": (
            "health.py lists samples by data_type: 2, 3, 70 and 256 entirely, 5 when objects.type is "
            "recorded and is not 2, 7 and 8 when they have a quantity and a provenance, 63 when the "
            "category value is not 0 or 1 and the origin product is a Watch, 118 when the quantity is "
            "recorded, 173 unless every metadata key of the sample is the transient key. Every other "
            "sample is listed here, with the reason. Data Type Name comes from the examiner's own query "
            "(QUERY DETTAGLIO HEALTH APPLE.sql) and from health.py (256, Wrist Temperature); any other "
            "type is left empty and the number is kept as stored. Times are UTC from the Cocoa values; "
            "Source Name comes from healthdb.sqlite when it is present. Watch samples are summarised "
            "by health.py (Watch Worn Data) rather than listed one by one, so 70 is not repeated here. "
            "Measured on a real extraction: rows of types 9, 10, 12, 182, 187, "
            "188 and 194; the reasons other than an unselected type are covered by synthetic tests only."
        ),
        "paths": ("*Health/healthdb_secure.sqlite*", "*Health/healthdb.sqlite*"),
        "output_types": "standard",
        "artifact_icon": "activity",
    }
}

from scripts.ilapfuncs import (artifact_processor, attach_sqlite_db_readonly, convert_cocoa_core_data_ts_to_utc,
                               get_sqlite_db_records)

# Names from the examiner's query and health.py; the typo "Hearth Rate" of the query is corrected.
TYPE_NAMES = {
    0: 'Body Mass Index', 1: 'Body Fat Percentage', 2: 'Height', 3: 'Weight', 5: 'Heart Rate', 7: 'Steps',
    8: 'Distance (Meters)', 9: 'Resting energy', 10: 'Active energy', 12: 'Flights climbed', 62: 'Body Temperature',
    63: 'Sleep', 67: 'Weekly calorie goal', 70: 'Watch on', 75: 'Stand', 76: 'Activity', 79: 'Workout',
    83: 'Cycling distance', 99: 'Mindful minutes', 118: 'Resting heart rate', 124: 'Cardio Fitness / VO2 max',
    137: 'Walking Heart Rate Average', 139: 'Heart Rate Variability', 140: 'High Heart Rate Notifications',
    173: 'Headphone Audio Levels', 182: 'Double Support Time', 183: 'Six-Minute Walk', 186: 'Stand Minutes',
    187: 'Walking Speed', 188: 'Step Length', 194: 'Walking Asymmetry', 199: 'Headphone Notifications',
    256: 'Wrist Temperature',
}

TRANSIENT = '_HKPrivateMetadataKeyHeadphoneAudioDataIsTransient'

# 1 when a health.py artifact lists the sample, mirroring the WHERE clauses of health.py.
_LISTED = f'''CASE
    WHEN s.data_type IN (2, 3, 70, 256) THEN 1
    WHEN s.data_type = 5 THEN o.type IS NOT NULL AND o.type != 2
    WHEN s.data_type IN (7, 8) THEN q.data_id IS NOT NULL AND p.ROWID IS NOT NULL
    WHEN s.data_type = 63 THEN coalesce(c.value NOT IN (0, 1) AND p.origin_product_type LIKE '%Watch%', 0)
    WHEN s.data_type = 118 THEN q.quantity IS NOT NULL
    WHEN s.data_type = 173 THEN NOT EXISTS (SELECT 1 FROM metadata_values m WHERE m.object_id = s.data_id)
        OR EXISTS (SELECT 1 FROM metadata_values m JOIN metadata_keys k ON k.ROWID = m.key_id
                   WHERE m.object_id = s.data_id AND k.key != '{TRANSIENT}')
    ELSE 0 END'''

_REASON = '''CASE s.data_type
    WHEN 5 THEN 'Heart rate whose object type is 2 or not recorded'
    WHEN 7 THEN 'Steps without a quantity or a provenance'
    WHEN 8 THEN 'Distance without a quantity or a provenance'
    WHEN 63 THEN 'Sleep not from a Watch, or with category value 0, 1 or none'
    WHEN 118 THEN 'Resting heart rate without a quantity'
    WHEN 173 THEN 'Headphone level whose only metadata key is the transient key'
    ELSE 'Data type not selected by health.py' END'''


def query(source_name):
    return f'''
    SELECT s.start_date, s.end_date, o.creation_date, s.data_type, {_REASON},
        q.quantity, q.original_quantity, u.unit_string, c.value, o.type, o.provenance, {source_name},
        (SELECT group_concat(k.key || '=' || coalesce(m.string_value, m.numerical_value, ''), ' | ')
         FROM metadata_values m JOIN metadata_keys k ON k.ROWID = m.key_id WHERE m.object_id = s.data_id),
        s.data_id
    FROM samples s
    LEFT JOIN quantity_samples q ON q.data_id = s.data_id
    LEFT JOIN unit_strings u ON u.ROWID = q.original_unit
    LEFT JOIN category_samples c ON c.data_id = s.data_id
    LEFT JOIN objects o ON o.data_id = s.data_id
    LEFT JOIN data_provenances p ON p.ROWID = o.provenance
    {'LEFT JOIN healthdb.sources src ON src.ROWID = p.source_id' if source_name != 'NULL' else ''}
    WHERE NOT ({_LISTED})
    ORDER BY s.start_date DESC, s.data_id
    '''


@artifact_processor
def health_other_samples(context):
    data_source = context.get_source_file_path('healthdb_secure.sqlite')
    healthdb = context.get_source_file_path('healthdb.sqlite')
    data_headers = (
        ('Start Time', 'datetime'), ('End Time', 'datetime'), ('Added', 'datetime'),
        'Data Type (as stored)', 'Data Type Name', 'Not in another artifact because',
        'Quantity', 'Original Quantity', 'Original Unit', 'Category Value (as stored)', 'Object Type (as stored)',
        'Provenance ID', 'Source Name', 'Metadata', 'Data ID')
    if not data_source:
        return data_headers, [], ''

    if healthdb:
        records = get_sqlite_db_records(data_source, query('src.name'), attach_sqlite_db_readonly(healthdb, 'healthdb'))
    else:
        records = get_sqlite_db_records(data_source, query('NULL'))

    data_list = []
    for r in records:
        data_list.append((
            convert_cocoa_core_data_ts_to_utc(r[0]), convert_cocoa_core_data_ts_to_utc(r[1]),
            convert_cocoa_core_data_ts_to_utc(r[2]), r[3], TYPE_NAMES.get(r[3], ''), r[4],
            r[5], r[6], r[7], r[8], r[9], r[10], r[11], r[12], r[13]))
    return data_headers, data_list, data_source
_REV = '7851d884b6ae8c6b5415'
