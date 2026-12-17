using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;

namespace AleappReader.Core.Tests;

public class WhisperSetupTests
{
    static string Sha(char c) => new(c, 64);
    const string U = "https://github.com/ggml-org/whisper.cpp/releases/download/";

    [Fact]
    public void Each_build_comes_from_the_newest_release_that_has_it_with_a_sha256()
    {
        var json = $$"""
        [
          {"tag_name":"b6000","published_at":"2026-05-03T00:00:00Z","assets":[{"name":"whisper-bin-x64.zip","size":1,"digest":"sha256:{{Sha('7')}}","browser_download_url":"https://elsewhere.example/whisper-bin-x64.zip"}]},
          {"tag_name":"v1.9.5","published_at":"2026-05-02T00:00:00Z","assets":[]},
          {"tag_name":"b9999","draft":true,"published_at":"2026-06-01T00:00:00Z","assets":[{"name":"whisper-bin-x64.zip","size":1,"digest":"sha256:{{Sha('9')}}","browser_download_url":"{{U}}draft"}]},
          {"tag_name":"b5454","prerelease":true,"published_at":"2026-05-01T00:00:00Z","assets":[
            {"name":"whisper-bin-x64.zip","size":10,"digest":"sha256:{{Sha('A')}}","browser_download_url":"{{U}}cpu"},
            {"name":"whisper-blas-bin-x64.zip","size":20,"browser_download_url":"{{U}}blas-no-digest"},
            {"name":"whisper-bin-win-cuda-12.4.0-x64.zip","size":30,"digest":"sha256:{{Sha('c')}}","browser_download_url":"{{U}}cuda12"},
            {"name":"whisper-bin-ubuntu-x64.tar.gz","size":40,"digest":"sha256:{{Sha('d')}}","browser_download_url":"{{U}}linux"}]},
          {"tag_name":"b5130","published_at":"2026-04-01T00:00:00Z","assets":[
            {"name":"whisper-bin-x64.zip","size":11,"digest":"sha256:{{Sha('e')}}","browser_download_url":"{{U}}old-cpu"},
            {"name":"whisper-blas-bin-x64.zip","size":21,"digest":"sha256:{{Sha('f')}}","browser_download_url":"{{U}}blas"},
            {"name":"whisper-cublas-11.8.0-bin-x64.zip","size":31,"digest":"sha256:{{Sha('1')}}","browser_download_url":"{{U}}cuda11"}]}
        ]
        """;
        var b = WhisperSetup.ParseBuilds(json).ToDictionary(x => x.Variant);
        Assert.Equal(["CPU", "CPU with OpenBLAS", "NVIDIA CUDA 12", "NVIDIA CUDA 11"], b.Keys);
        Assert.Equal(("b5454", U + "cpu", Sha('a')), (b["CPU"].Tag, b["CPU"].File.Url, b["CPU"].File.Sha256)); // not b6000's, served elsewhere
        Assert.Equal(("b5130", U + "blas"), (b["CPU with OpenBLAS"].Tag, b["CPU with OpenBLAS"].File.Url));
        Assert.Equal("whisper-bin-win-cuda-12.4.0-x64.zip", b["NVIDIA CUDA 12"].File.Name);
        Assert.Equal("whisper-cublas-11.8.0-bin-x64.zip", b["NVIDIA CUDA 11"].File.Name);
        Assert.Empty(WhisperSetup.ParseBuilds("[]"));
    }

    [Fact]
    public void A_name_or_digest_with_a_trailing_newline_is_not_a_match()
    {
        var json = $$"""
        [{"tag_name":"b1","published_at":"2026-01-01T00:00:00Z","assets":[
          {"name":"whisper-bin-x64.zip\n","size":1,"digest":"sha256:{{Sha('a')}}","browser_download_url":"{{U}}a"},
          {"name":"whisper-blas-bin-x64.zip","size":1,"digest":"sha256:{{Sha('b')}}\n","browser_download_url":"{{U}}b"}]}]
        """;
        Assert.Empty(WhisperSetup.ParseBuilds(json));
        Assert.Empty(WhisperSetup.ParseModels($$$"""[{"path":"ggml-tiny.bin\n","size":5,"lfs":{"oid":"{{{Sha('c')}}}"}}]"""));
    }

    [Fact]
    public void Generated_python_literals_escape_by_code_point()
    {
        Assert.Equal("\"a\\\"b\\\\c\"", ModuleGenerator.Py("a\"b\\c"));
        Assert.Equal("\"\\xe8\\n\"".Replace("\\n", "\\x0a"), ModuleGenerator.Py("è\n"));
        Assert.Equal("\"\\U0001f600\"", ModuleGenerator.Py("😀")); // one character in Python, not two surrogates
    }

    [Fact]
    public void Models_are_the_top_level_ggml_files_with_their_lfs_sha256()
    {
        var json = $$$"""
        [
          {"type":"file","path":".gitattributes","size":1477},
          {"type":"file","path":"ggml-tiny.bin","size":77691713,"lfs":{"oid":"{{{Sha('b')}}}","size":77691713}},
          {"type":"file","path":"ggml-large-v3-turbo-q5_0.bin","size":574041195,"lfs":{"oid":"{{{Sha('3')}}}"}},
          {"type":"file","path":"ggml-no-lfs.bin","size":5},
          {"type":"file","path":"sub/ggml-x.bin","size":5,"lfs":{"oid":"{{{Sha('4')}}}"}},
          {"type":"file","path":"ggml-tiny-encoder.mlmodelc.zip","size":5,"lfs":{"oid":"{{{Sha('5')}}}"}}
        ]
        """;
        var m = WhisperSetup.ParseModels(json);
        Assert.Equal(["ggml-tiny.bin", "ggml-large-v3-turbo-q5_0.bin"], m.Select(x => x.Name));
        Assert.Equal(new WhisperSetup.Download("ggml-tiny.bin", 77691713, Sha('b'), "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-tiny.bin"), m[0]);
    }

    sealed class Serve(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    [Fact]
    public async Task A_download_is_kept_only_when_its_size_and_sha256_match()
    {
        var dir = Directory.CreateTempSubdirectory("whisper").FullName;
        try
        {
            var body = "model bytes"u8.ToArray();
            using var http = new HttpClient(new Serve(body));
            var good = new WhisperSetup.Download("ggml-x.bin", body.Length, Convert.ToHexStringLower(SHA256.HashData(body)), "https://x/m");
            var path = await WhisperSetup.Fetch(good, dir, null, CancellationToken.None, http);
            Assert.Equal(body, File.ReadAllBytes(path));

            File.Delete(path);
            var e = await Assert.ThrowsAsync<AiException>(() => WhisperSetup.Fetch(good with { Sha256 = Sha('0') }, dir, null, CancellationToken.None, http));
            Assert.Contains("SHA-256", e.Message);
            await Assert.ThrowsAsync<AiException>(() => WhisperSetup.Fetch(good with { Size = 99 }, dir, null, CancellationToken.None, http));
            e = await Assert.ThrowsAsync<AiException>(() => WhisperSetup.Fetch(good with { Size = 3 }, dir, null, CancellationToken.None, http));
            Assert.Contains("more than", e.Message); // stopped while still receiving
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // 1 s of a 440 Hz tone, encoded by a full ffmpeg (MSYS2's: libopus, libopencore_amrnb, aac, libmp3lame)
    [Theory]
    [InlineData("opus")]
    [InlineData("amr")]
    [InlineData("m4a")]
    [InlineData("mp3")]
    public async Task The_bundled_ffmpeg_turns_phone_audio_into_the_wav_whisper_reads(string ext)
    {
        var ff = WhisperCpp.BundledFfmpeg;
        Assert.NotNull(ff);
        var dir = Directory.CreateTempSubdirectory("ffmpeg").FullName;
        try
        {
            var wav = Path.Combine(dir, "out.wav");
            await WhisperCpp.ToWav(ff, Path.Combine(AppContext.BaseDirectory, "Fixtures", "tone_440hz_1s." + ext), wav, CancellationToken.None);
            var h = File.ReadAllBytes(wav);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(h, 0, 4));
            Assert.Equal(1, System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(h.AsSpan(22)));     // mono
            Assert.Equal(16000, System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(24))); // 16 kHz
            Assert.InRange(h.Length, 30000, 36000); // about one second
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Unpacking_puts_the_program_in_bin_and_models_go_beside_it()
    {
        var dir = Directory.CreateTempSubdirectory("whisper").FullName;
        try
        {
            var zip = Path.Combine(dir, "w.zip");
            using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
                foreach (var f in new[] { "Release/whisper-cli.exe", "Release/ggml.dll" })
                    using (var w = new StreamWriter(z.CreateEntry(f).Open())) w.Write(f);
            var folder = Path.Combine(dir, "whisper");
            Directory.CreateDirectory(Path.Combine(folder, "bin"));
            File.WriteAllText(Path.Combine(folder, "bin", "stale.dll"), "");

            // a bin LEXIS did not install (an extraction's system\bin, another program's) is refused and left as it was
            Assert.Throws<AiException>(() => WhisperSetup.Unpack(zip, folder));
            Assert.True(File.Exists(Path.Combine(folder, "bin", "stale.dll")));

            // install.log beside it does not make it LEXIS's (a model download writes one too): only the marker inside bin does
            File.WriteAllText(Path.Combine(folder, WhisperSetup.LogName), "");
            Assert.Throws<AiException>(() => WhisperSetup.Unpack(zip, folder));
            Directory.Delete(Path.Combine(folder, "bin"), true);

            var exe = WhisperSetup.Unpack(zip, folder);
            Assert.Equal(Path.Combine(folder, "bin", "whisper-cli.exe"), exe);
            Assert.Equal([WhisperSetup.Marker, "ggml.dll", "whisper-cli.exe"], Directory.GetFiles(Path.Combine(folder, "bin")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal(exe, WhisperSetup.Unpack(zip, folder)); // its own bin is replaced
            Assert.Empty(Directory.GetDirectories(folder, "bin.*.new"));

            var models = WhisperSetup.ModelFolder(exe);
            Assert.Equal(Path.Combine(folder, "models"), models);
            Directory.CreateDirectory(models);
            Assert.Contains(WhisperCpp.ModelFolders(exe), f => Path.GetFullPath(f) == models);
            Assert.Equal(Path.Combine(dir, "models"), WhisperSetup.ModelFolder(Path.Combine(dir, "whisper-cli.exe")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Sweep_deletes_only_old_lexis_work_folders()
    {
        var root = Directory.CreateTempSubdirectory("sweep-").FullName;
        try
        {
            DirectoryInfo Make(string name, double hoursAgo)
            {
                var d = Directory.CreateDirectory(Path.Combine(root, name));
                File.WriteAllText(Path.Combine(d.FullName, "f"), "x");
                d.LastWriteTimeUtc = DateTime.UtcNow.AddHours(-hoursAgo);
                return d;
            }
            var old = Make("lexis-video-a", 10);
            var fresh = Make("lexis-whisper-b", 1);
            var other = Make("lexis-cases", 10);
            Assert.Equal(0, TempWork.Sweep(TimeSpan.FromHours(6), root));
            Assert.False(Directory.Exists(old.FullName));
            Assert.True(Directory.Exists(fresh.FullName));
            Assert.True(Directory.Exists(other.FullName));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SweepSessions_deletes_the_sessions_of_a_gone_LEXIS_and_never_a_running_one()
    {
        var root = Directory.CreateTempSubdirectory("sessions-").FullName;
        try
        {
            string Make(string name, bool locked)
            {
                var d = Path.Combine(root, name);
                Directory.CreateDirectory(Path.Combine(d, "AleappReader"));
                File.WriteAllText(Path.Combine(d, "AleappReader", "copy.db"), "x");
                if (locked) File.WriteAllText(Path.Combine(d, TempWork.LockName), "");
                return d;
            }
            var gone = Make("a", true);
            var running = Make("b", true);
            var making = Make("c", false); // no lock yet: a session being made right now
            var old = Make("d", false);
            Directory.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-2));
            using (new FileStream(Path.Combine(running, TempWork.LockName), FileMode.Open, FileAccess.Write, FileShare.None)) // its LEXIS runs
                TempWork.SweepSessions(root);
            Assert.False(Directory.Exists(gone));
            Assert.False(Directory.Exists(old));
            Assert.True(File.Exists(Path.Combine(running, "AleappReader", "copy.db")));
            Assert.True(File.Exists(Path.Combine(running, TempWork.LockName)));
            Assert.True(Directory.Exists(making));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DeleteTree_removes_read_only_copies_and_keeps_a_file_still_open()
    {
        var root = Directory.CreateTempSubdirectory("tree-").FullName;
        try
        {
            var copy = Path.Combine(root, "a", "b", "copy.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllText(copy, "x");
            File.SetAttributes(copy, FileAttributes.ReadOnly);
            using (new FileStream(copy, FileMode.Open, FileAccess.Read, FileShare.Read)) // another program has it open
                Assert.False(TempWork.DeleteTree(Path.Combine(root, "a")));
            Assert.True(File.Exists(copy));
            Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly)); // still read-only: it may be handed out again
            Assert.True(TempWork.DeleteTree(Path.Combine(root, "a")));
            Assert.False(Directory.Exists(Path.Combine(root, "a")));
            Assert.True(TempWork.DeleteTree(Path.Combine(root, "missing")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void DeleteTree_and_the_start_sweep_remove_a_junction_but_never_what_it_points_to()
    {
        var root = Directory.CreateTempSubdirectory("links-").FullName;
        var outside = Path.Combine(root, "outside");
        var precious = Path.Combine(outside, "0123456789abcdef.db"); // a name the sweep would take, were it entered
        try
        {
            Directory.CreateDirectory(outside);
            File.WriteAllText(precious, "x");
            File.SetAttributes(precious, FileAttributes.ReadOnly);
            void Junction(string link)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(link)!);
                using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{outside}\"")
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
                p.WaitForExit();
                Assert.True(Directory.Exists(link));
            }

            Junction(Path.Combine(root, "tree", "a", "link"));
            Assert.True(TempWork.DeleteTree(Path.Combine(root, "tree")));
            Junction(Path.Combine(root, "self"));
            Assert.True(TempWork.DeleteTree(Path.Combine(root, "self"))); // the folder itself a junction

            var temp = Path.Combine(root, "temp");
            const string g = "0123456789abcdef0123456789abcdef";
            Junction(Path.Combine(temp, "AleappReader", "sources")); // a shared folder that is a link: not entered
            Junction(Path.Combine(temp, "LEXIS-sqlite", g));          // a copy folder that is a link: only the link goes
            var found = TempWork.Leftovers(temp);
            Assert.Equal(Path.Combine(temp, "LEXIS-sqlite", g), Assert.Single(found).FullName);
            Assert.Equal(0, TempWork.Delete(found));
            Assert.False(Directory.Exists(Path.Combine(temp, "LEXIS-sqlite", g)));

            Assert.True(File.Exists(precious));
            Assert.True(File.GetAttributes(precious).HasFlag(FileAttributes.ReadOnly));
        }
        finally
        {
            if (File.Exists(precious)) File.SetAttributes(precious, FileAttributes.Normal);
            TempWork.DeleteTree(root); // Directory.Delete fails on the junction left: see DeleteTree
        }
    }

    [Fact]
    public void Leftovers_are_what_LEXIS_names_and_existed_before_this_run()
    {
        var temp = Directory.CreateTempSubdirectory("copies-").FullName;
        try
        {
            string Make(string rel)
            {
                var path = Path.GetFullPath(Path.Combine(temp, rel));
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, "x");
                File.SetAttributes(path, FileAttributes.ReadOnly);
                return path;
            }
            const string g = "0123456789abcdef0123456789abcdef";
            Make($"AleappReader/extraction/{g}/0123456789abcdef/note.txt");
            Make("AleappReader/extraction/0123456789abcdef/old.jpg"); // before per-run folders
            var held = Make($"AleappReader/extraction/{g.Replace('0', 'f')}/held.jpg");
            Make($"AleappReader/backup/{g}.db");
            Make("AleappReader/sources/0123456789ab/photo.jpg");
            Make($"AleappReader/{g}/Case/report.db");
            Make($"AleappReader/pc_{g}/case.zip");
            Make($"LEXIS-sqlite/{g}/msgstore.db");
            Make($"LEXIS-text/{g}/index.db");
            // not LEXIS's temp names: what LEXIS keeps when TEMP is its own data folder, and other programs' files
            var keep = new[] { "AleappReader/extraction/located.txt", "AleappReader/tags/0123456789ABCDEF.db", "AleappReader/whisper/model.bin",
                "AleappReader/engine/1a2b3c/aleapp.exe", "AleappReader/errors.log", "AleappReader/backup/notes.db", "other/keep.txt" }.Select(Make).ToList();
            var found = TempWork.Leftovers(temp);
            Assert.Equal(9, found.Count);
            keep.Add(Make($"AleappReader/extraction/{g.Replace('0', 'e')}/mine.jpg")); // made by this run, after the list was taken
            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.Equal(1, TempWork.Delete(found));
            Assert.True(File.GetAttributes(held).HasFlag(FileAttributes.ReadOnly));
            Assert.Equal(0, TempWork.Delete(found));
            Assert.Equal(keep.Order(), Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories).Order());
            Assert.Equal(["backup", "engine", "extraction", "sources", "tags", "whisper"],
                Directory.EnumerateDirectories(Path.Combine(temp, "AleappReader")).Select(Path.GetFileName).Order());
        }
        finally
        {
            foreach (var f in Directory.EnumerateFiles(temp, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
            Directory.Delete(temp, true);
        }
    }

    [Fact]
    public void The_build_installed_is_read_from_install_log_to_offer_its_update()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"whisper-log-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dir, "bin"));
        try
        {
            var exe = Path.Combine(dir, "bin", "whisper-cli.exe");
            Assert.Null(WhisperSetup.InstalledBuild(exe));   // installed by hand: nothing logged
            File.WriteAllLines(Path.Combine(dir, WhisperSetup.LogName),
            [
                "2026-01-01 10:00:00 UTC\twhisper-bin-x64.zip\t100\tsha256 aa\thttps://github.com/ggml-org/whisper.cpp/releases/download/b5000/whisper-bin-x64.zip\t" + exe,
                "2026-01-01 10:01:00 UTC\tggml-base.bin\t200\tsha256 bb\thttps://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.bin\tx",
                "2026-02-01 10:00:00 UTC\twhisper-bin-x64.zip\t100\tsha256 cc\thttps://github.com/ggml-org/whisper.cpp/releases/download/b5454/whisper-bin-x64.zip\t" + exe,
            ]);
            Assert.Equal(("whisper-bin-x64.zip", "b5454"), WhisperSetup.InstalledBuild(exe));
        }
        finally { Directory.Delete(dir, true); }
    }
}
