using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>An Android WhatsApp category as LEXIS reports it (Account ID and App added): one-to-one, group and channel
/// messages of one account under two installs (WhatsApp, WhatsApp Business) and one message with no account, a media file in
/// the group and in a channel whose name reads as a group ID, a backup's messages, stories with an account column and contacts without one. Separate from <see cref="SyntheticCase"/>, which keeps
/// a single chat artifact.</summary>
public sealed class ChatTreeCase : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    public string Report => Path.Combine(Root, "ALEAPP_Reports_test");
    public const string Account = "+391110000001";
    public const string Backup = "msgstore-2024-05-01.1.db.crypt15";

    public ChatTreeCase()
    {
        Directory.CreateDirectory(Report);
        File.WriteAllText(Path.Combine(Report, "_lava_data.lava"), """
        {
          "lava_schema_version": 2,
          "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "C:/in/extraction.zip", "param_type": "zip", "param_profile": null,
          "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db",
          "modules": [{"module_name": "WhatsApp", "module_status": "Complete"}],
          "artifacts": {
            "WhatsApp": [
              {"artifact_key": "wa_one", "name": "WhatsApp - One To One Messages", "tablename": "wa_one", "module": "WhatsApp", "record_count": 8,
               "column_map": {"ts": "Timestamp", "chat_id": "Chat ID", "chat_name": "Chat Name", "body": "Message", "direction": "Direction",
                              "sender": "Sender", "sender_jid": "Sender JID", "account_id": "Account ID", "app": "App"},
               "object_columns": [{"name": "ts", "type": "datetime"}],
               "data_views": {"conversation": {"conversationDiscriminatorColumn": "chat_id", "conversationLabelColumn": "chat_name",
                 "textColumn": "body", "directionColumn": "direction", "directionSentValue": "Outgoing", "timeColumn": "ts",
                 "senderColumn": "sender", "sentMessageStaticLabel": "Local User"}}},
              {"artifact_key": "wa_group", "name": "WhatsApp - Group Messages", "tablename": "wa_group", "module": "WhatsApp", "record_count": 2,
               "column_map": {"ts": "Timestamp", "group_jid": "Group JID", "group_name": "Conversation Name", "body": "Message",
                              "direction": "Direction", "sender": "Sending Party", "sender_jid": "Sending Party JID",
                              "account_id": "Account ID", "app": "App", "media": "Media"},
               "object_columns": [{"name": "ts", "type": "datetime"}],
               "data_views": {"conversation": {"conversationDiscriminatorColumn": "group_jid", "conversationLabelColumn": "group_name",
                 "textColumn": "body", "directionColumn": "direction", "directionSentValue": "Outgoing", "timeColumn": "ts",
                 "senderColumn": "sender", "sentMessageStaticLabel": "Local User", "mediaColumn": "media"}}},
              {"artifact_key": "wa_channel", "name": "WhatsApp - Channel Messages", "tablename": "wa_channel", "module": "WhatsApp", "record_count": 2,
               "column_map": {"ts": "Message Timestamp", "channel": "Channel Name", "body": "Message", "direction": "Message Direction",
                              "account_id": "Account ID", "app": "App", "media": "Media"},
               "object_columns": [{"name": "ts", "type": "datetime"}],
               "data_views": {"conversation": {"conversationDiscriminatorColumn": "channel", "conversationLabelColumn": "channel",
                 "textColumn": "body", "directionColumn": "direction", "directionSentValue": "Outgoing", "timeColumn": "ts",
                 "senderColumn": "channel", "mediaColumn": "media"}}},
              {"artifact_key": "wa_backup", "name": "WhatsApp Backups - One To One Messages", "tablename": "wa_backup", "module": "WhatsApp", "record_count": 2,
               "column_map": {"ts": "Timestamp", "chat_id": "Chat ID", "chat_name": "Chat Name", "body": "Message", "direction": "Direction",
                              "sender": "Sender", "sender_jid": "Sender JID", "backup": "Backup", "in_active": "In Active Database"},
               "object_columns": [{"name": "ts", "type": "datetime"}],
               "data_views": {"conversation": {"conversationDiscriminatorColumn": "chat_id", "conversationLabelColumn": "chat_name",
                 "textColumn": "body", "directionColumn": "direction", "directionSentValue": "Outgoing", "timeColumn": "ts",
                 "senderColumn": "sender", "sentMessageStaticLabel": "Local User"}}},
              {"artifact_key": "wa_stories", "name": "WhatsApp - Stories", "tablename": "wa_stories", "module": "WhatsApp", "record_count": 3,
               "column_map": {"ts": "Timestamp", "caption": "Caption", "account_id": "Account ID"},
               "object_columns": [{"name": "ts", "type": "datetime"}]},
              {"artifact_key": "wa_contacts", "name": "WhatsApp - Contacts", "tablename": "wa_contacts", "module": "WhatsApp", "record_count": 2,
               "column_map": {"name": "Name", "number": "Number"}}
            ]
          }
        }
        """);
        using var con = new SqliteConnection($"Data Source={Path.Combine(Report, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec("""
            CREATE TABLE wa_one (ts INTEGER, chat_id TEXT, chat_name TEXT, body TEXT, direction TEXT, sender TEXT, sender_jid TEXT, account_id TEXT, app TEXT);
            INSERT INTO wa_one VALUES (1714557600,'a@s.whatsapp.net','Anna','Ciao','Incoming','Anna','a@s.whatsapp.net','+391110000001','WhatsApp');
            INSERT INTO wa_one VALUES (1714557660,'a@s.whatsapp.net','Anna','Ciao Anna','Outgoing',NULL,NULL,'+391110000001','WhatsApp');
            INSERT INTO wa_one VALUES (1714557720,'status@broadcast',NULL,'My status','Incoming','Bruno','b@s.whatsapp.net','+391110000001','WhatsApp');
            INSERT INTO wa_one VALUES (1714557780,'x-two','Two','Hi all','Incoming','Anna','a@s.whatsapp.net','+391110000001','WhatsApp');
            INSERT INTO wa_one VALUES (1714557840,'x-two','Two','Hello','Incoming','Carla','c@s.whatsapp.net','+391110000001','WhatsApp');
            INSERT INTO wa_one VALUES (1714557900,'d@s.whatsapp.net','Dario','Business hello','Incoming','Dario','d@s.whatsapp.net','+391110000001','WhatsApp Business');
            INSERT INTO wa_one VALUES (1714557960,'d@s.whatsapp.net','Dario','Reply','Outgoing',NULL,NULL,'+391110000001','WhatsApp Business');
            INSERT INTO wa_one VALUES (1714558020,'e@s.whatsapp.net','Elsa','Who is this','Incoming','Elsa','e@s.whatsapp.net',NULL,'WhatsApp');
            CREATE TABLE wa_group (ts INTEGER, group_jid TEXT, group_name TEXT, body TEXT, direction TEXT, sender TEXT, sender_jid TEXT, account_id TEXT, app TEXT, media TEXT);
            INSERT INTO wa_group VALUES (1714558080,'123@g.us','Family','Dinner?','Incoming','Anna','a@s.whatsapp.net','+391110000001','WhatsApp','ref_group');
            INSERT INTO wa_group VALUES (1714558140,'123@g.us','Family','Yes','Outgoing',NULL,NULL,'+391110000001','WhatsApp',NULL);
            CREATE TABLE wa_channel (ts INTEGER, channel TEXT, body TEXT, direction TEXT, account_id TEXT, app TEXT, media TEXT);
            INSERT INTO wa_channel VALUES (1714558200,'News','Headline','Incoming','+391110000001','WhatsApp',NULL);
            INSERT INTO wa_channel VALUES (1714558230,'Group Deals','Offer','Incoming','+391110000001','WhatsApp','ref_channel');
            CREATE TABLE wa_backup (ts INTEGER, chat_id TEXT, chat_name TEXT, body TEXT, direction TEXT, sender TEXT, sender_jid TEXT, backup TEXT, in_active TEXT);
            INSERT INTO wa_backup VALUES (1714557600,'a@s.whatsapp.net','Anna','Ciao','Incoming','Anna','a@s.whatsapp.net','msgstore-2024-05-01.1.db.crypt15','Yes');
            INSERT INTO wa_backup VALUES (1714557660,'a@s.whatsapp.net','Anna','Ciao Anna','Outgoing',NULL,NULL,'msgstore-2024-05-01.1.db.crypt15','Yes');
            CREATE TABLE wa_stories (ts INTEGER, caption TEXT, account_id TEXT);
            INSERT INTO wa_stories VALUES (1714558260,'Beach','+391110000001');
            INSERT INTO wa_stories VALUES (1714558320,'Sunset','+391110000001');
            INSERT INTO wa_stories VALUES (1714558380,'Old',NULL);
            CREATE TABLE wa_contacts (name TEXT, number TEXT);
            INSERT INTO wa_contacts VALUES ('Anna','+393331111111');
            INSERT INTO wa_contacts VALUES ('Dario','+393334444444');
            """);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}
