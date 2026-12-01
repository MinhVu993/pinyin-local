using Microsoft.Data.Sqlite;

namespace PinyinIme.Tests;

/// <summary>
/// Fast, deterministic offline SQLite test dictionary fixture using the exact Spec §3.3 schema.
/// Reusable across storage, candidate engine, and input session unit tests.
/// </summary>
public sealed class TestDictionaryFixture : IDisposable
{
    private readonly string _tempDir;

    public string DbPath { get; }

    public TestDictionaryFixture()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"pinyin_ime_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        DbPath = Path.Combine(_tempDir, "test_dict.db");
        CreateAndSeedDatabase(DbPath);
    }

    private static void CreateAndSeedDatabase(string dbPath)
    {
        var connStr = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(connStr);
        conn.Open();

        using (var schemaCmd = conn.CreateCommand())
        {
            schemaCmd.CommandText = """
                CREATE TABLE entries (
                    id           INTEGER PRIMARY KEY,
                    simplified   TEXT    NOT NULL,
                    pinyin_plain TEXT    NOT NULL,
                    pinyin_tone  TEXT    NOT NULL,
                    initials     TEXT    NOT NULL,
                    char_len     INTEGER NOT NULL,
                    freq         INTEGER NOT NULL,
                    hanviet      TEXT    NOT NULL DEFAULT '',
                    meaning_vi   TEXT    NOT NULL DEFAULT ''
                );

                CREATE TABLE char_readings (
                    char         TEXT    NOT NULL,
                    pinyin_plain TEXT    NOT NULL,
                    pinyin_tone  TEXT    NOT NULL,
                    hanviet      TEXT    NOT NULL DEFAULT '',
                    meaning_vi   TEXT    NOT NULL DEFAULT '',
                    freq         INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (char, pinyin_plain)
                );

                CREATE INDEX idx_entries_pinyin   ON entries (pinyin_plain, freq DESC);
                CREATE INDEX idx_entries_initials ON entries (initials, char_len, freq DESC);
                CREATE INDEX idx_entries_text     ON entries (simplified);
                CREATE INDEX idx_char_pinyin      ON char_readings (pinyin_plain, freq DESC);
                """;
            schemaCmd.ExecuteNonQuery();
        }

        using var tx = conn.BeginTransaction();

        var charReadings = new (string Char, string Plain, string Tone, string HanViet, string MeaningVi, int Freq)[]
        {
            ("我", "wo", "wǒ", "ngã", "tôi", 100000),
            ("想", "xiang", "xiǎng", "tưởng", "muốn; nghĩ", 90000),
            ("去", "qu", "qù", "khứ", "đi", 88000),
            ("北", "bei", "běi", "bắc", "phía bắc", 82000),
            ("京", "jing", "jīng", "kinh", "kinh đô", 78000),
            ("你", "ni", "nǐ", "nễ", "bạn", 96000),
            ("泥", "ni", "ní", "nê", "bùn", 42000),
            ("拟", "ni", "nǐ", "nghĩ", "dự thảo", 35000),
            ("妮", "ni", "nī", "ni", "cô gái", 28000),
            ("逆", "ni", "nì", "nghịch", "ngược lại", 26000),
            ("尼", "ni", "ní", "ni", "ni cô", 22000),
            ("腻", "ni", "nì", "nhị", "ngấy; mịn", 18000),
            ("匿", "ni", "nì", "nặc", "ẩn náu", 14000),
            ("霓", "ni", "ní", "nghê", "cầu vồng", 10000),
            ("溺", "ni", "nì", "nịch", "chết đuối", 8000),
            ("好", "hao", "hǎo", "hảo", "tốt", 94000),
            ("中", "zhong", "zhōng", "trung", "ở giữa; Trung Quốc", 97000),
            ("国", "guo", "guó", "quốc", "đất nước", 93000),
            ("整", "zheng", "zhěng", "chỉnh", "nguyên vẹn", 60000),
            ("个", "ge", "gè", "cá", "cái", 95000),
            ("祖", "zu", "zǔ", "tổ", "tổ tiên", 55000),
            ("西", "xi", "xī", "tây", "phía tây", 80000),
            ("安", "an", "ān", "an", "bình an", 79000),
            ("先", "xian", "xiān", "tiên", "trước", 86000),
            ("现", "xian", "xiàn", "hiện", "hiện tại", 84000),
            ("绿", "lv", "lǜ", "lục", "xanh lá", 64000),
            ("色", "se", "sè", "sắc", "màu sắc", 74000),
            ("头", "tou", "tóu", "đầu", "cái đầu", 77000),
            ("发", "fa", "fā", "phát", "phát ra", 85000),
            ("可", "ke", "kě", "khả", "có thể", 89000),
            ("能", "neng", "néng", "năng", "năng lực", 87000),
            ("三", "san", "sān", "tam", "số ba", 91000),
            ("蛋", "dan", "dàn", "đản", "trứng", 58000),
            ("糕", "gao", "gāo", "cao", "bánh ngọt", 46000),
            ("文", "wen", "wén", "văn", "văn tự", 76000),
            ("吃", "chi", "chī", "ngật", "ăn", 73000),
            ("饭", "fan", "fàn", "phạn", "cơm", 71000),
            ("上", "shang", "shàng", "thượng", "trên", 92000),
            ("海", "hai", "hǎi", "hải", "biển", 75000),
            ("长", "chang", "cháng", "trường", "dài", 81000),
            ("长", "zhang", "zhǎng", "trưởng", "lớn lên; trưởng", 52000),
            ("行", "xing", "xíng", "hành", "đi; được", 79000),
            ("行", "hang", "háng", "hàng", "hàng; ngành", 48000)
        };

        using (var charCmd = conn.CreateCommand())
        {
            charCmd.Transaction = tx;
            charCmd.CommandText = """
                INSERT INTO char_readings (char, pinyin_plain, pinyin_tone, hanviet, meaning_vi, freq)
                VALUES ($ch, $plain, $tone, $hv, $mv, $freq)
                """;
            var pCh = charCmd.Parameters.Add("$ch", SqliteType.Text);
            var pPlain = charCmd.Parameters.Add("$plain", SqliteType.Text);
            var pTone = charCmd.Parameters.Add("$tone", SqliteType.Text);
            var pHv = charCmd.Parameters.Add("$hv", SqliteType.Text);
            var pMv = charCmd.Parameters.Add("$mv", SqliteType.Text);
            var pFreq = charCmd.Parameters.Add("$freq", SqliteType.Integer);

            foreach (var r in charReadings)
            {
                pCh.Value = r.Char;
                pPlain.Value = r.Plain;
                pTone.Value = r.Tone;
                pHv.Value = r.HanViet;
                pMv.Value = r.MeaningVi;
                pFreq.Value = r.Freq;
                charCmd.ExecuteNonQuery();
            }
        }

        var entries = new List<(string Simplified, string Plain, string Tone, string Initials, int CharLen, int Freq, string HanViet, string MeaningVi)>
        {
            // Multi-character phrases
            ("我想", "wo xiang", "wǒ xiǎng", "w x", 2, 90000, "ngã tưởng", "tôi muốn"),
            ("北京", "bei jing", "běi jīng", "b j", 2, 92000, "bắc kinh", "Bắc Kinh"),
            ("去北京", "qu bei jing", "qù běi jīng", "q b j", 3, 60000, "khứ bắc kinh", "đi Bắc Kinh"),
            ("你好", "ni hao", "nǐ hǎo", "n h", 2, 95000, "nễ hảo", "xin chào"),
            ("拟好", "ni hao", "nǐ hǎo", "n h", 2, 40000, "nghĩ hảo", "soạn thảo xong"),
            ("妮好", "ni hao", "nī hǎo", "n h", 2, 15000, "ni hảo", "cô bé tốt"),
            ("中国", "zhong guo", "zhōng guó", "z g", 2, 98000, "trung quốc", "Trung Quốc"),
            ("整个", "zheng ge", "zhěng gè", "z g", 2, 75000, "chỉnh cá", "toàn bộ"),
            ("祖国", "zu guo", "zǔ guó", "z g", 2, 70000, "tổ quốc", "tổ quốc"),
            ("西安", "xi an", "xī ān", "x a", 2, 80000, "tây an", "Tây An"),
            ("绿色", "lv se", "lǜ sè", "l s", 2, 72000, "lục sắc", "màu xanh lá"),
            ("头发", "tou fa", "tóu fa", "t f", 2, 68000, "đầu phát", "tóc"),
            ("发现", "fa xian", "fā xiàn", "f x", 2, 85000, "phát hiện", "phát hiện"),
            ("可能", "ke neng", "kě néng", "k n", 2, 88000, "khả năng", "có thể"),
            ("三个", "san ge", "sān gè", "s g", 2, 65000, "tam cá", "ba cái"),
            ("蛋糕", "dan gao", "dàn gāo", "d g", 2, 62000, "đản cao", "bánh ngọt"),
            ("中文", "zhong wen", "zhōng wén", "z w", 2, 82000, "trung văn", "tiếng Trung"),
            ("吃饭", "chi fan", "chī fàn", "c f", 2, 78000, "ngật phạn", "ăn cơm"),
            ("上海", "shang hai", "shàng hǎi", "s h", 2, 84000, "thượng hải", "Thượng Hải")
        };

        // Also mirror single-char readings into entries table just like data/pinyin_dict.db
        foreach (var r in charReadings)
        {
            entries.Add((r.Char, r.Plain, r.Tone, r.Plain[0].ToString(), 1, r.Freq, r.HanViet, r.MeaningVi));
        }

        using (var entryCmd = conn.CreateCommand())
        {
            entryCmd.Transaction = tx;
            entryCmd.CommandText = """
                INSERT INTO entries (simplified, pinyin_plain, pinyin_tone, initials, char_len, freq, hanviet, meaning_vi)
                VALUES ($simp, $plain, $tone, $init, $len, $freq, $hv, $mv)
                """;
            var pSimp = entryCmd.Parameters.Add("$simp", SqliteType.Text);
            var pPlain = entryCmd.Parameters.Add("$plain", SqliteType.Text);
            var pTone = entryCmd.Parameters.Add("$tone", SqliteType.Text);
            var pInit = entryCmd.Parameters.Add("$init", SqliteType.Text);
            var pLen = entryCmd.Parameters.Add("$len", SqliteType.Integer);
            var pFreq = entryCmd.Parameters.Add("$freq", SqliteType.Integer);
            var pHv = entryCmd.Parameters.Add("$hv", SqliteType.Text);
            var pMv = entryCmd.Parameters.Add("$mv", SqliteType.Text);

            foreach (var e in entries)
            {
                pSimp.Value = e.Simplified;
                pPlain.Value = e.Plain;
                pTone.Value = e.Tone;
                pInit.Value = e.Initials;
                pLen.Value = e.CharLen;
                pFreq.Value = e.Freq;
                pHv.Value = e.HanViet;
                pMv.Value = e.MeaningVi;
                entryCmd.ExecuteNonQuery();
            }
        }

        tx.Commit();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of temp test directory.
        }
    }
}
