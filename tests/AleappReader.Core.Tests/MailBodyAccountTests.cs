using System.Text;

namespace AleappReader.Core.Tests;

/// <summary>Task 154: an email's original HTML from its message, and Apple Mail's accounts from its mailboxes. The
/// messages are written here (invented values), in the shapes Apple Mail's .emlx files take.</summary>
public class MailBodyAccountTests
{
    static ColumnInfo C(string display, string? type = null) => new(display.ToLowerInvariant().Replace(' ', '_').Replace("?", ""), display, type);

    [Fact]
    public void Apple_Mail_messages_are_emails_with_their_mailbox()
    {
        // iLEAPP mailprotect's columns
        var v = EmailView.Infer([C("Date Sent", "datetime"), C("Date Received", "datetime"), C("Address"), C("Comment"), C("To Recipients"),
            C("Subject"), C("Summary"), C("Read?"), C("Flagged?"), C("Deleted"), C("Mailbox"), C("Attachment Names"), C("Global Message ID")]);
        Assert.NotNull(v);
        Assert.Equal(("address", "comment", "to_recipients", "summary", "mailbox", "read"), (v!.From, v.FromName, v.To, v.Preview, v.Folder, v.Read));
        Assert.Null(v.Account);
    }

    [Fact]
    public void The_account_of_a_mailbox_is_its_URL_authority_named_by_the_device_accounts()
    {
        var names = new Dictionary<string, string> { ["AAAA-1111"] = "someone@example.com (Gmail)" };
        Assert.Equal("someone@example.com (Gmail)", MailAccounts.Of("imap://AAAA-1111/%5BGmail%5D/%5CA", names));
        Assert.Equal("BBBB-2222", MailAccounts.Of("ews://BBBB-2222/Inbox", names));
        Assert.Equal("", MailAccounts.Of("INBOX", names));
        Assert.Equal("", MailAccounts.Of("", names));
    }

    [Fact]
    public void The_HTML_part_of_an_emlx_is_its_body_decoded()
    {
        var message = string.Join("\r\n",
            "From: A <a@example.com>", "Subject: test", "MIME-Version: 1.0",
            "Content-Type: multipart/alternative;", "\tboundary=\"b1\"", "",
            "--b1", "Content-Type: text/plain; charset=utf-8", "Content-Transfer-Encoding: base64", "",
            Convert.ToBase64String(Encoding.UTF8.GetBytes("Ciao è")), "",
            "--b1", "Content-Type: text/html; charset=\"utf-8\"", "Content-Transfer-Encoding: quoted-printable", "",
            "<html><body><p>Ciao =C3=A8 a=", "ll</p></body></html>", "",
            "--b1--", "");
        var bytes = Encoding.ASCII.GetBytes(message);
        var emlx = Encoding.ASCII.GetBytes($"{bytes.Length}\n").Concat(bytes).Concat(Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><plist/>")).ToArray();

        Assert.Equal(bytes, Mime.EmlxMessage(emlx));
        Assert.Equal("<html><body><p>Ciao è all</p></body></html>", Mime.Html(Mime.EmlxMessage(emlx))!.Trim());
    }

    [Fact]
    public void A_text_only_message_is_shown_as_preformatted_text_and_HTML_in_a_body_is_recognised()
    {
        var html = Mime.Html(Encoding.ASCII.GetBytes("Subject: x\r\nContent-Type: text/plain\r\n\r\n<b> & line\r\n"));
        Assert.Contains("&lt;b&gt; &amp; line", html);
        Assert.StartsWith("<pre", html);
        Assert.True(EmailBody.LooksHtml("<div dir=\"ltr\">Hello</div>"));
        Assert.False(EmailBody.LooksHtml("1 < 2 and a <placeholder>"));
    }
}
