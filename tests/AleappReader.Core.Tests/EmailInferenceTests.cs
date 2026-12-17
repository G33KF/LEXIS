namespace AleappReader.Core.Tests;

public class EmailInferenceTests
{
    static ColumnInfo C(string display, string? type = null) => new(display.ToLowerInvariant().Replace(' ', '_'), display, type);

    static IReadOnlyList<ColumnInfo> Cols(params string[] names) => [C("Timestamp", "datetime"), .. names.Select(n => C(n))];

    [Fact]
    public void A_log_with_an_execution_thread_is_not_a_chat_but_notifications_with_a_sender_stay()
    {
        // Outlook - App Version History: Thread is the app's execution thread, nobody sends anything
        Assert.Null(ConversationView.Infer(Cols("Event", "App Version", "Log Level (as stored)", "Thread", "Component", "Message", "Source File")));
        Assert.NotNull(ConversationView.Infer(Cols("Thread", "Sender", "Text")));
        Assert.NotNull(ConversationView.Infer(Cols("Thread ID", "Message")));
    }

    [Fact]
    public void Mail_tables_are_read_from_their_column_names()
    {
        // Android Email - Messages (AOSP and HONOR Email), with the LEXIS columns after the public ones
        var h = EmailView.Infer([C("Timestamp (UTC)", "datetime"), C("Android User"), C("App"), C("Account"), C("Mailbox"), C("Mailbox Type"),
                                 C("From"), C("To"), C("CC"), C("BCC"), C("Reply-To"), C("Subject"), C("Body Text"), C("HTML Body (as text)"),
                                 C("HTML Links"), C("Attachments"), C("Read (flagRead)"), C("Favorite (flagFavorite)"), C("Load State"),
                                 C("Message-ID"), C("Server ID"), C("Message Row ID"), C("Server Timestamp (UTC)", "datetime"), C("Snippet"),
                                 C("Attachment Details")])!;
        Assert.Equal(("timestamp_(utc)", "from", "to", "cc", "bcc", "subject", "snippet", "body_text", "mailbox", "account", "attachments", "read_(flagread)"),
            (h.Time, h.From, h.To, h.Cc, h.Bcc, h.Subject, h.Preview, h.Body, h.Folder, h.Account, h.Attachments, h.Read));
        Assert.Null(h.Html); // HTML Body (as text) is text, not HTML

        // Gmail - IMAP Mailbox Emails: the HTML body and the sender's name in their own columns
        var g = EmailView.Infer(Cols("Account", "Snippet", "Body(TXT)", "Body(HTML)", "Recipient", "Reply To", "Subject Line", "From",
                                     "Display Name", "Read", "Attachments", "Mailbox Folder"))!;
        Assert.Equal(("body(txt)", "body(html)", "from", "display_name", "recipient", "subject_line", "mailbox_folder"),
            (g.Body, g.Html, g.From, g.FromName, g.To, g.Subject, g.Folder));

        // Gmail - App Emails: no sender column, the recipient is enough
        Assert.NotNull(EmailView.Infer(Cols("Account", "Email ID", "Message", "Recipient", "Recipient Name", "Reply To", "Subject Line", "Mailed By")));
        // Gmail - App Emails since ALEAPP d3bec722: the sender is the thread summary's
        var app = EmailView.Infer(Cols("Account", "Email ID", "Message", "Recipient", "Reply To", "Subject Line", "Thread Sender",
                                       "Thread Sender Name", "Labels", "Folder"))!;
        Assert.Equal(("thread_sender", "thread_sender_name", "folder"), (app.From, app.FromName, app.Folder));
        // FairEmail: the date is text, not typed
        var f = EmailView.Infer([C("Date Received"), C("Date Sent"), C("Mail Account"), C("Folder"), C("Sender Address"), C("Sender Name"),
                                 C("Recipient Address"), C("Subject"), C("Preview")])!;
        Assert.Equal(("date_received", "sender_address", "sender_name", "recipient_address"), (f.Time, f.From, f.FromName, f.To));
        // K9Mail
        Assert.Equal("from_address", EmailView.Infer(Cols("Account", "Folder", "Subject", "Message Preview", "From Address", "To Address", "Content"))!.From);
        // iLEAPP GMX, WEB.DE and 1&1 Mail - Messages: the body is Body Text
        var ui = EmailView.Infer(Cols("App", "Account", "Folder", "Sender", "To", "CC", "Subject", "Preview", "Body Text", "Read"))!;
        Assert.Equal(("sender", "body_text", "preview"), (ui.From, ui.Body, ui.Preview));
    }

    [Fact]
    public void Emails_are_listed_newest_first_with_the_name_beside_the_address_and_the_body_as_preview()
    {
        using var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        con.Open();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE mail (timestamp INTEGER, \"from\" TEXT, display_name TEXT, recipient TEXT, subject_line TEXT, \"body(txt)\" TEXT, attachments TEXT);" +
                              "INSERT INTO mail VALUES (1700000000, 'a@x.org', 'Anna', 'b@y.org', 'old', 'first  line\nsecond', ''), " +
                              "(1800000000, 'c@x.org', '', 'd@y.org', 'new', 'body', 'f.pdf'), (1750000000, 'e@x.org', 'e@x.org', '', 'mid', '', '0')";
            cmd.ExecuteNonQuery();
        }
        var cols = Cols("From", "Display Name", "Recipient", "Subject Line", "Body(TXT)", "Attachments");
        var a = new ArtifactInfo { Category = "Gmail", Name = "Mail", TableName = "mail", Columns = cols, Email = EmailView.Infer(cols) };
        var (items, cut) = Emails.Load(con, [a], 2);
        Assert.Equal(["new", "mid"], items.Select(i => i.Subject));
        Assert.Equal([a], cut);
        Assert.Equal(("c@x.org", true), (items[0].From, items[0].HasAttachments));
        Assert.Equal(("e@x.org", false), (items[1].From, items[1].HasAttachments)); // the name equal to the address is not repeated
        var all = Emails.Load(con, [a], 10).Items;
        Assert.Equal(("Anna <a@x.org>", "first line second"), (all[2].From, all[2].Preview));
        Assert.Contains("first  line\nsecond", all[2].Cells); // the filter reads the body as stored
    }

    /// <summary>Two mail tables (one stored timestamp, one text date like FairEmail's), invented values.</summary>
    [Fact]
    public void Emails_of_several_tables_are_ordered_by_instant_and_text_dates_follow()
    {
        using var con = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        con.Open();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "CREATE TABLE m1 (timestamp INTEGER, \"from\" TEXT, recipient TEXT, subject_line TEXT);" +
                              "INSERT INTO m1 VALUES (1700000000, 'a@x.org', 'b@y.org', 'old'), (1800000000, 'c@x.org', 'd@y.org', 'new');" +
                              "CREATE TABLE m2 (date_received TEXT, sender_address TEXT, recipient_address TEXT, subject TEXT);" +
                              "INSERT INTO m2 VALUES ('Tue, 5 Mar 2024 10:00:00', 'e@x.org', 'f@y.org', 'text1'), ('Wed, 6 Mar 2024 10:00:00', 'g@x.org', 'h@y.org', 'text2')";
            cmd.ExecuteNonQuery();
        }
        var c1 = Cols("From", "Recipient", "Subject Line");
        IReadOnlyList<ColumnInfo> c2 = [C("Date Received"), C("Sender Address"), C("Recipient Address"), C("Subject")];
        var a1 = new ArtifactInfo { Category = "Gmail", Name = "Mail", TableName = "m1", Columns = c1, Email = EmailView.Infer(c1) };
        var a2 = new ArtifactInfo { Category = "FairEmail", Name = "Mail", TableName = "m2", Columns = c2, Email = EmailView.Infer(c2) };
        var items = Emails.Load(con, [a2, a1], 10).Items;
        // "Tue…"/"Wed…" sort above "2023…"/"2027…" as text; by instant the stored timestamps come first, newest first
        Assert.Equal(["new", "old", "text2", "text1"], items.Select(i => i.Subject));
    }

    [Fact]
    public void A_subject_alone_is_not_an_email()
    {
        // Android Dropbox, Offline Pages, Outlook - Accounts (the token's subject)
        Assert.Null(EmailView.Infer(Cols("Tag", "Process", "Subject", "First Body Line")));
        Assert.Null(EmailView.Infer(Cols("File", "Web Source", "Subject", "MIME Date")));
        Assert.Null(EmailView.Infer(Cols("Email", "Login Name", "Display Name", "Subject", "Realm")));
        Assert.Null(EmailView.Infer([C("From"), C("To"), C("Subject")])); // no date
    }
}
