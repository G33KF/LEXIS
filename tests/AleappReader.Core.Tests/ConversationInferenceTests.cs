namespace AleappReader.Core.Tests;

public class ConversationInferenceTests
{
    static ColumnInfo C(string display, string? type = null) => new(display.ToLowerInvariant().Replace(' ', '_'), display, type);

    [Fact]
    public void A_table_of_messages_that_declares_no_conversation_view_is_read_as_one_from_its_column_names()
    {
        // Telegram - Messages
        var v = ConversationView.Infer([C("Timestamp", "datetime"), C("Dialog ID"), C("Chat"), C("Direction"), C("Sender ID"), C("Sender"),
                                        C("Message"), C("Recorded Media Path"), C("Media File", "media"), C("Read State"), C("Message ID")])!;
        Assert.Equal(("dialog_id", "chat", "message", "direction", "timestamp", "sender", "media_file"),
            (v.Discriminator, v.LabelColumn, v.Text, v.Direction, v.Time, v.Sender, v.Media));
        Assert.True(v.IsSent("Outgoing"));
        Assert.False(v.IsSent("Incoming"));
        // a declared value is matched as it is
        Assert.True((v with { SentValue = "1" }).IsSent(" 1 "));

        // without the chat a message belongs to, or a date, or a text: not a conversation
        Assert.Null(ConversationView.Infer([C("Timestamp", "datetime"), C("Message"), C("Sender")]));
        Assert.Null(ConversationView.Infer([C("Chat"), C("Message")]));
        Assert.Null(ConversationView.Infer([C("Timestamp", "datetime"), C("Chat"), C("Message ID")]));

        // WeChat iOS: chats by partner, named by the partner's name; a direction kept as stored is shown, never read as sent
        var w = ConversationView.Infer([C("CreateTime", "datetime"), C("Direction (as stored)"), C("Type (as stored)"), C("Message"),
                                        C("Message Source"), C("Chat Partner"), C("Chat Partner Name"), C("Source File")])!;
        Assert.Equal(("chat_partner", "chat_partner_name", "message", null), (w.Discriminator, w.LabelColumn, w.Text, w.Direction));
        Assert.Equal(["direction_(as_stored)"], w.Extra);

        // no sender name: the identifier recorded for the sender (WhatsApp iOS - Group Events), never ahead of a name
        var g = ConversationView.Infer([C("Event Timestamp", "datetime"), C("Group Event Type (as stored)"), C("Text"), C("From JID"),
                                        C("Chat JID"), C("Chat Name")])!;
        Assert.Equal(("chat_name", "text", "from_jid"), (g.Discriminator, g.Text, g.Sender));
    }

    [Fact]
    public void A_log_of_what_happened_to_messages_where_nobody_writes_is_not_a_chat()
    {
        // WhatsApp - Message Receipts Per Recipient
        Assert.Null(ConversationView.Infer([C("Receipt Timestamp", "datetime"), C("Read Timestamp", "datetime"), C("Played Timestamp", "datetime"),
            C("Message Timestamp", "datetime"), C("Recipient JID"), C("Recipient WA Name"), C("Chat JID"), C("Chat Name"), C("Message"),
            C("Message Type (as stored)"), C("Key ID")]));
        // WhatsApp - System Events
        Assert.Null(ConversationView.Infer([C("Event Timestamp", "datetime"), C("Action Type (as stored)"), C("Chat JID"), C("Chat Name"),
            C("Text"), C("Affected Participants"), C("Old JID"), C("New JID"), C("Prior Value"), C("Is Me Joined (as stored)")]));
    }

    [Fact]
    public void A_table_read_from_the_database_a_declared_chat_of_its_category_shows_is_not_a_second_chat()
    {
        const string cols = """ "column_map":{"time":"Timestamp","text":"Text","chat_name":"Chat Name"},"object_columns":[{"name":"time","type":"datetime"}] """;
        string Art(string table, string path, string views = "") =>
            $$"""{"tablename":"{{table}}","source_path":"{{path}}",{{cols}}{{views}}}""";
        const string declared = """ ,"data_views":{"conversation":{"conversationDiscriminatorColumn":"chat_name","textColumn":"text","timeColumn":"time"}} """;
        var wa = string.Join(",", Art("messages", "/data/data/com.whatsapp/databases/msgstore.db", declared),
            Art("receipts", @"C:\\case\\data\\com.whatsapp\\databases\\MSGSTORE.DB"), Art("other", "/data/data/com.whatsapp/databases/other.db"));
        var m = LavaManifest.Parse(System.Text.Json.JsonDocument.Parse(
            $$$"""{"artifacts":{"WhatsApp":[{{{wa}}}],"Telegram":[{{{Art("tg", "/data/data/x/databases/msgstore.db")}}}]}}""").RootElement);
        Assert.Equal([true, false, true, true], m.Artifacts.Select(a => a.Conversation is not null));
    }
}
