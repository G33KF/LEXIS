using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace AleappReader.Core.Tests;

/// <summary>A LAVA case (laid out like ALEAPP's output) holding only a Secret Calculator vault: the inventory
/// artifact (2 locked rows) and its _key sibling (salt hex / wrapped base64 / hash hex, built with AesGcm on the
/// encrypt side for a known 4-digit PIN). EncryptedBlobs() returns the Conceal blob per encrypted path. The
/// decrypt side (VaultCrypto) ignores the GCM tag and recovers via the keystream, so it needs no Python.</summary>
public sealed class VaultCase : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "AleappReaderTests", Guid.NewGuid().ToString("N"));
    public string Report => Path.Combine(Root, "ALEAPP_Reports_test");

    public const string Pin = "0003";                                  // low → brute finds it in a few tries
    static readonly byte[] Master = [.. Enumerable.Range(0, 32).Select(i => (byte)i)];
    static readonly byte[] Salt = Encoding.UTF8.GetBytes("salt-16-bytes!!!");   // 16 bytes
    static readonly byte[] WrapIv = Encoding.UTF8.GetBytes("wrapiv-12byt");     // 12 bytes
    static readonly byte[] FileIv = Encoding.UTF8.GetBytes("fileiv-12byt");     // 12 bytes

    public string[] EncPaths { get; } =
    [
        "data/data/com.photovault.secret.calculator/files/calculator_encrypted_DoNotDelete/guid-1",
        "data/data/com.photovault.secret.calculator/files/calculator_encrypted_DoNotDelete/guid-2",
    ];

    static byte[] Jpeg(int i) => [0xFF, 0xD8, 0xFF, 0xE0, (byte)i, .. Enumerable.Range(0, 39).Select(x => (byte)x)];

    /// <summary>enc_path → Conceal media blob (2-byte header, 12-byte IV, ct, 16-byte tag) for the real master.</summary>
    public Dictionary<string, byte[]> EncryptedBlobs()
    {
        var d = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (int i = 0; i < EncPaths.Length; i++) d[EncPaths[i]] = MediaFor(Master, Jpeg(i));
        return d;
    }

    static byte[] WrappedFor(string pin)
    {
        var wk = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), Salt, 4096, HashAlgorithmName.SHA256, 32);
        var ct = new byte[32]; var tag = new byte[16];
        using var gcm = new AesGcm(wk, 16);
        gcm.Encrypt(WrapIv, Master, ct, tag);
        return [0, 0, .. WrapIv, .. ct, .. tag];                       // 2+12+32+16 = 62
    }
    static byte[] MediaFor(byte[] key, byte[] pt)
    {
        var ct = new byte[pt.Length]; var tag = new byte[16];
        using var gcm = new AesGcm(key, 16);
        gcm.Encrypt(FileIv, pt, ct, tag);
        return [0, 0, .. FileIv, .. ct, .. tag];
    }

    /// <summary>The extraction folder ALEAPP "read": the encrypted originals laid down at their real paths, so
    /// VaultUnlock's public path (ExtractionFiles.Open → Read) finds them. Points param_input at it.</summary>
    public string Extraction => Path.Combine(Root, "extraction");

    public VaultCase()
    {
        Directory.CreateDirectory(Path.Combine(Report, "media"));
        Directory.CreateDirectory(Path.Combine(Report, "_Timeline"));

        foreach (var (enc, blob) in EncryptedBlobs())
        {
            var p = Path.Combine(Extraction, enc.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, blob);
        }

        File.WriteAllText(Path.Combine(Report, "_lava_data.lava"), ("""
        {
          "lava_schema_version": 2,
          "parser_info": {"leapp_name": "ALEAPP", "leapp_version": "test"},
          "param_input": "__EXTRACTION__", "param_type": "fs", "param_profile": null,
          "processing_status": "Complete",
          "lava_db_name": "_lava_artifacts.db",
          "modules": [{"module_name": "secretcalcphotovault", "module_status": "Complete"}],
          "artifacts": {
            "Vault": [
              {
                "artifact_key": "secretcalcphotovault", "name": "Secret Calculator Photo Vault",
                "tablename": "secretcalcphotovault", "module": "secretcalcphotovault",
                "column_map": {"enc_source": "Encrypted Source", "dec_status": "Decryption Status",
                               "media": "Media", "dec_file": "Decrypted File"},
                "record_count": 2,
                "object_columns": [{"name": "media", "type": "media"}]
              },
              {
                "artifact_key": "secretcalcphotovault_key", "name": "Secret Calculator Vault Key",
                "tablename": "secretcalcphotovault_key", "module": "secretcalcphotovault",
                "column_map": {"salt": "PBKDF2 Salt", "wrapped": "Wrapped Key", "hash": "Key Hash"},
                "record_count": 1
              }
            ]
          }
        }
        """).Replace("__EXTRACTION__", Extraction.Replace('\\', '/')));

        var saltHex = Convert.ToHexString(Salt);
        var wrappedB64 = Convert.ToBase64String(WrappedFor(Pin));
        var hashHex = Convert.ToHexString(SHA256.HashData(Master));

        using var con = new SqliteConnection($"Data Source={Path.Combine(Report, "_lava_artifacts.db")};Pooling=False");
        con.Open();
        con.Exec("""
            CREATE TABLE "secretcalcphotovault" ("enc_source" TEXT, "dec_status" TEXT, "media" TEXT, "dec_file" TEXT);
            CREATE TABLE "secretcalcphotovault_key" ("salt" TEXT, "wrapped" TEXT, "hash" TEXT);
            CREATE TABLE _lava_media_items (id TEXT PRIMARY KEY, source_path TEXT, extraction_path TEXT, type TEXT,
              metadata TEXT, created_at INTEGER, updated_at INTEGER, is_embedded INTEGER);
            CREATE TABLE _lava_media_references (id TEXT PRIMARY KEY, media_item_id TEXT, module_name TEXT, artifact_name TEXT, name TEXT);
            CREATE VIEW _lava_media_info AS SELECT lmr.id as 'media_ref_id', lmr.media_item_id, lmr.module_name, lmr.artifact_name,
              lmr.name, lmi.source_path, lmi.extraction_path, lmi.type, lmi.metadata, lmi.created_at, lmi.updated_at, lmi.is_embedded
              FROM _lava_media_references as lmr LEFT JOIN _lava_media_items as lmi ON lmr.media_item_id = lmi.id;
            """);
        foreach (var enc in EncPaths)
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = "INSERT INTO secretcalcphotovault(enc_source,dec_status,media,dec_file) VALUES(@e,'Locked (no PIN)',NULL,NULL)";
            cmd.Parameters.AddWithValue("@e", enc);
            cmd.ExecuteNonQuery();
        }
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "INSERT INTO secretcalcphotovault_key(salt,wrapped,hash) VALUES(@s,@w,@h)";
            cmd.Parameters.AddWithValue("@s", saltHex);
            cmd.Parameters.AddWithValue("@w", wrappedB64);
            cmd.Parameters.AddWithValue("@h", hashHex);
            cmd.ExecuteNonQuery();
        }

        using var tl = new SqliteConnection($"Data Source={Path.Combine(Report, "_Timeline", "tl.db")};Pooling=False");
        tl.Open();
        tl.Exec("CREATE TABLE data(key TEXT, activity TEXT, datalist TEXT);");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Root, true); } catch (IOException) { }
    }
}
