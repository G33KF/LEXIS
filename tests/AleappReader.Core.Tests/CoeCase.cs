using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>A synthetic device with events on all four COE lanes around T0.</summary>
public sealed class CoeCase : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    public string Report => Path.Combine(Root, "ALEAPP_Reports_coe");
    public const long T0 = 1714557600; // 2024-05-01 10:00:00 UTC

    public CoeCase()
    {
        Directory.CreateDirectory(Path.Combine(Report, "media"));
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3];
        File.WriteAllBytes(Path.Combine(Report, "media", "aaa.jpg"), jpeg);
        File.WriteAllBytes(Path.Combine(Report, "media", "bbb.jpg"), jpeg); // same bytes, other file
        File.WriteAllText(Path.Combine(Report, "_lava_data.lava"), """
        {
          "lava_schema_version": 2,
          "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/extraction.zip", "param_type": "zip", "param_profile": null,
          "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db",
          "modules": [{"module_name": "coe", "module_status": "Complete"}],
          "artifacts": {
            "Messages": [{
              "artifact_key": "get_chat", "name": "WhatsApp - Messages", "tablename": "get_chat", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "thread_id": "Thread ID", "body": "Body",
                             "direction": "Direction", "from": "From", "media": "Media", "msg_id": "Message ID", "chat_name": "Chat Name"},
              "record_count": 6,
              "object_columns": [{"name": "timestamp", "type": "datetime"}, {"name": "media", "type": "media"}],
              "data_views": {"conversation": {"conversationDiscriminatorColumn": "thread_id", "conversationLabelColumn": "chat_name", "textColumn": "body",
                "directionColumn": "direction", "directionSentValue": "Sent", "timeColumn": "timestamp",
                "senderColumn": "from", "sentMessageStaticLabel": "Local User", "mediaColumn": "media"}}
            }],
            "Calls": [{
              "artifact_key": "get_calls", "name": "Call Logs", "tablename": "get_calls", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "number": "Number", "duration": "Duration"},
              "record_count": 3,
              "object_columns": [{"name": "timestamp", "type": "datetime"}]
            }],
            "System & Logs": [{
              "artifact_key": "get_logcat", "name": "Device Usage (logcat)", "tablename": "get_logcat", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "event": "Event", "package": "Package"},
              "record_count": 5,
              "object_columns": [{"name": "timestamp", "type": "datetime"}]
            }, {
              "artifact_key": "get_notif", "name": "Notifications", "tablename": "get_notif", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "package": "Package", "title": "Title"},
              "record_count": 1,
              "object_columns": [{"name": "timestamp", "type": "datetime"}]
            }],
            "Network Usage": [{
              "artifact_key": "get_net", "name": "Netstats", "tablename": "get_net", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "rx_bytes": "Bytes"},
              "record_count": 1,
              "object_columns": [{"name": "timestamp", "type": "datetime"}]
            }],
            "Locations": [{
              "artifact_key": "get_gps", "name": "GPS Points", "tablename": "get_gps", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "latitude": "Latitude", "longitude": "Longitude"},
              "record_count": 2,
              "object_columns": [{"name": "timestamp", "type": "datetime"}]
            }],
            "Media": [{
              "artifact_key": "get_gallery", "name": "Gallery", "tablename": "get_gallery", "module": "coe",
              "column_map": {"timestamp": "Timestamp", "media": "Media", "name": "Name"},
              "record_count": 2,
              "object_columns": [{"name": "timestamp", "type": "datetime"}, {"name": "media", "type": "media"}]
            }]
          }
        }
        """);
        using var con = new SqliteConnection($"Data Source={Path.Combine(Report, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec($"""
            CREATE TABLE get_chat (timestamp INTEGER, thread_id TEXT, body TEXT, direction TEXT, "from" TEXT, media TEXT, msg_id TEXT, chat_name TEXT);
            INSERT INTO get_chat VALUES ({T0 - 60},'1','ciao','Received','+393331111111',NULL,'m1',NULL);
            INSERT INTO get_chat VALUES ({T0},'1','arrivo','Sent','+393331111111','ref1','m2',NULL);
            INSERT INTO get_chat VALUES ({T0 + 30},'2','ok','Received','+393332222222',NULL,'m3',NULL);
            INSERT INTO get_chat VALUES ({T0 + 20000},'family','chi viene?','Received','+393335555555',NULL,'m4',NULL);
            INSERT INTO get_chat VALUES ({T0 + 20010},'family','io','Received','+393336666666',NULL,'m5',NULL);
            INSERT INTO get_chat VALUES ({T0 + 20020},'393335555555@s.whatsapp.net','ti chiamo','Sent',NULL,NULL,'m6','Mario');
            CREATE TABLE get_calls (timestamp INTEGER, number TEXT, duration INTEGER);
            INSERT INTO get_calls VALUES ({T0 + 300},'+393331111111',40);
            INSERT INTO get_calls VALUES ({T0 + 10800},'+393339999999',5);
            INSERT INTO get_calls VALUES ({T0 + 20030},'+393335555555',12);
            CREATE TABLE get_logcat (timestamp INTEGER, event TEXT, package TEXT);
            INSERT INTO get_logcat VALUES ({T0 - 120},'screen on','');
            INSERT INTO get_logcat VALUES ({T0 - 110},'unlock','');
            INSERT INTO get_logcat VALUES ({T0 - 85},'Activity resumed','com.whatsapp');
            INSERT INTO get_logcat VALUES ({T0 + 400},'screen off','');
            INSERT INTO get_logcat VALUES ({T0 + 10801},'screen on','');
            CREATE TABLE get_notif (timestamp INTEGER, package TEXT, title TEXT);
            INSERT INTO get_notif VALUES ({T0 - 100},'com.whatsapp','Anna');
            CREATE TABLE get_net (timestamp INTEGER, rx_bytes INTEGER);
            INSERT INTO get_net VALUES ({T0 + 50},100);
            CREATE TABLE get_gps (timestamp INTEGER, latitude REAL, longitude REAL);
            INSERT INTO get_gps VALUES ({T0 - 30},45.4642,9.19);
            INSERT INTO get_gps VALUES ({T0 + 600},45.4650,9.191);
            CREATE TABLE get_gallery (timestamp INTEGER, media TEXT, name TEXT);
            INSERT INTO get_gallery VALUES ({T0 + 5},'ref2','bbb.jpg');
            INSERT INTO get_gallery VALUES ({T0 + 6},'ref3','aaa.jpg');
            CREATE TABLE _lava_media_items (id TEXT PRIMARY KEY, source_path TEXT, extraction_path TEXT, type TEXT,
              metadata TEXT, created_at INTEGER, updated_at INTEGER, is_embedded INTEGER);
            CREATE TABLE _lava_media_references (id TEXT PRIMARY KEY, media_item_id TEXT, module_name TEXT, artifact_name TEXT, name TEXT);
            CREATE VIEW _lava_media_info AS SELECT lmr.id as 'media_ref_id', lmr.media_item_id, lmr.module_name, lmr.artifact_name,
              lmr.name, lmi.source_path, lmi.extraction_path, lmi.type, lmi.metadata, lmi.created_at, lmi.updated_at, lmi.is_embedded
              FROM _lava_media_references as lmr LEFT JOIN _lava_media_items as lmi ON lmr.media_item_id = lmi.id;
            INSERT INTO _lava_media_items VALUES ('i1','/data/a.jpg','media/aaa.jpg','image/jpeg','',0,0,0);
            INSERT INTO _lava_media_items VALUES ('i2','/data/b.jpg','media/bbb.jpg','image/jpeg','',0,0,0);
            INSERT INTO _lava_media_references VALUES ('ref1','i1','coe','WhatsApp - Messages','a.jpg');
            INSERT INTO _lava_media_references VALUES ('ref2','i2','coe','Gallery','b.jpg');
            INSERT INTO _lava_media_references VALUES ('ref3','i1','coe','Gallery','a.jpg');
            """);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}
