using System.IO;

namespace AleappReader.App;

/// <summary>LEXIS-errors.log beside the exe, so the examiner can hand over what went wrong; in LOCALAPPDATA\AleappReader
/// when the exe's folder is not writable. Appends only; a log that cannot be written never stops the app.</summary>
public static class ErrorLog
{
    const string Name = "LEXIS-errors.log";

    /// <summary>One entry: <paramref name="context"/> (what was being done, on what), then the exception. Detailed (Settings,
    /// the default): the exception text with where in the code it failed, and <paramref name="more"/> (e.g. the processing
    /// log). Short: only the exception's type and message.</summary>
    public static void Write(string where, string? context, Exception e, string? more = null)
    {
        var nl = Environment.NewLine;
        var text = (context is null ? "" : context + nl)
                 + (Settings.Current.DetailedErrorLog ? e + (more is null ? "" : nl + more) : $"{e.GetType().Name}: {e.Message}");
        var entry = $"==== {DateTime.Now:O} · {where} · LEXIS {typeof(ErrorLog).Assembly.GetName().Version}{nl}{text}{nl}{nl}";
        foreach (var dir in new[] { Path.GetDirectoryName(Environment.ProcessPath),
                                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AleappReader") })
            try
            {
                if (string.IsNullOrEmpty(dir)) continue;
                Directory.CreateDirectory(dir);
                // shared for writing: two LEXIS failing at the same moment both get their entry in (a few tries if one holds it)
                var bytes = System.Text.Encoding.UTF8.GetBytes(entry);
                for (var i = 0; ; i++)
                    try
                    {
                        using var f = new FileStream(Path.Combine(dir, Name), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                        f.Write(bytes);
                        return;
                    }
                    catch (IOException) when (i < 4) { Thread.Sleep(30); }
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
