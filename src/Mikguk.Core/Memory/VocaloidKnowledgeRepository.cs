// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Data.Sqlite;
using Mikguk.Core.Localization;

namespace Mikguk.Core.Memory;

public sealed record VocaloidSongFact(
    long Id,
    long? VocaDbId,
    string TitleKo,
    string TitleJa,
    string TitleEn,
    string Aliases,
    string Producer,
    string Vocalists,
    int? ReleaseYear,
    string MoodTags,
    string SeasonTags,
    string Notes)
{
    private static readonly (string From, string To)[] ProducerReadingMap =
    [
        ("DECO*27", "데코니나(DECO*27)"),
        ("PinocchioP", "피노키오피(PinocchioP)"),
        ("ピノキオピー", "피노키오피"),
        ("ゆうゆ", "유우유"),
        ("柊マグネタイト", "히이라기 마그네타이트"),
        ("ハチ", "하치"),
        ("黒うさP", "쿠로우사P"),
        ("ジミーサムP", "지미섬P"),
        ("稲葉曇", "이나바 쿠모리"),
        ("きくお", "키쿠오"),
        ("いよわ", "이요와"),
        ("すりぃ", "스리이"),
        ("ツミキ", "츠미키"),
        ("煮ル果実", "니루 카지츠"),
        ("てにをは", "테니오하"),
        ("バルーン", "벌룬"),
        ("ラマーズP", "라마즈P"),
        ("かいりきベア", "카이리키 베어"),
        ("Kairiki Bear", "카이리키 베어"),
        ("ナユタン星人", "나유탄 성인"),
        ("カンザキイオリ", "칸자키 이오리"),
        ("みきとP", "미키토P"),
        ("じん", "진(자연의 적P)"),
        ("ぬゆり", "누유리"),
        ("蝶々P", "초쵸P"),
        ("れるりり", "레루리리"),
        ("まらしぃ", "마라시"),
        ("黒うさ", "쿠로우사"),
        ("米津玄師", "요네즈 켄시"),
        ("八王子P", "하치오지P"),
        ("sasakure.UK", "사사쿠레 UK"),
        ("wowaka", "와와카"),
    ];

    private static readonly (string From, string To)[] VocalistReadingMap =
    [
        ("初音ミク", "하츠네 미쿠"),
        ("Hatsune Miku", "하츠네 미쿠"),
        ("鏡音リン", "카가미네 린"),
        ("Kagamine Rin", "카가미네 린"),
        ("鏡音レン", "카가미네 렌"),
        ("Kagamine Len", "카가미네 렌"),
        ("巡音ルカ", "메구리네 루카"),
        ("Megurine Luka", "메구리네 루카"),
        ("重音テト", "카사네 테토"),
        ("Kasane Teto", "카사네 테토"),
    ];

    private static string NormalizeProducerDisplay(string producer)
    {
        if (string.IsNullOrWhiteSpace(producer)) return "미상";
        var result = producer;
        foreach (var (from, to) in ProducerReadingMap)
            result = result.Replace(from, to, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    private static string NormalizeVocalistDisplay(string vocalists)
    {
        if (string.IsNullOrWhiteSpace(vocalists)) return "하츠네 미쿠";
        var result = vocalists;
        foreach (var (from, to) in VocalistReadingMap)
            result = result.Replace(from, to, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    /// <summary>
    /// 곡↔작곡가 환각 차단을 위한 1:1 고정 쌍 포맷.
    /// </summary>
    public string ToFactLine()
    {
        var title = !string.IsNullOrWhiteSpace(TitleKo) ? TitleKo
            : !string.IsNullOrWhiteSpace(TitleEn) ? TitleEn
            : TitleJa;
        var year = ReleaseYear.HasValue ? $" / {ReleaseYear.Value}" : string.Empty;
        var producer = NormalizeProducerDisplay(Producer);
        var vocalists = NormalizeVocalistDisplay(Vocalists);
        var moodPart = string.IsNullOrWhiteSpace(MoodTags) ? string.Empty : $" [분위기: {MoodTags}]";
        var notePart = string.IsNullOrWhiteSpace(Notes) ? string.Empty : $" — {Notes}";
        return $"{title} — 작곡: {producer} ({vocalists}{year}){moodPart}{notePart}";
    }
}

public sealed record VocaloidProducerFact(
    long Id,
    string Name,
    string Aliases,
    string NotableSongs,
    string Notes);

public sealed record VocaloidCharacterFact(
    long Id,
    string Name,
    string Affiliation,
    string Engine,
    bool IsOfficialCrypton,
    string Notes);

public sealed record VocaloidEventMediaFact(
    long Id,
    string Name,
    string Category,
    string Description);

public sealed record VocaloidLoreFact(
    long Id,
    string Topic,
    bool IsOfficial,
    string FactText,
    string CommonMistake);

public sealed record VocaloidKbStats(
    int Songs,
    int Producers,
    int Characters,
    int EventsMedia,
    int LoreFacts);

/// <summary>
/// 전역 공용(읽기 전용) 보컬로이드·하츠네 미쿠 지식 DB (`vocaloid_kb.db`) 저장소 및 다양성 샘플링 RAG 조회기.
/// </summary>
public sealed class VocaloidKnowledgeRepository : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly string _dbPath;

    public VocaloidKnowledgeRepository(string dbPath, bool readOnly = true)
    {
        _dbPath = Path.GetFullPath(dbPath);
        if (!readOnly)
        {
            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
        };
        _conn = new SqliteConnection(builder.ToString());
        _conn.Open();
        if (!readOnly)
        {
            using var pragma = _conn.CreateCommand();
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
            EnsureSchema();
        }
    }

    public string DbPath => _dbPath;

    public void EnsureSchema()
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS songs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                vocadb_id INTEGER UNIQUE,
                title_ko TEXT NOT NULL DEFAULT '',
                title_ja TEXT NOT NULL DEFAULT '',
                title_en TEXT NOT NULL DEFAULT '',
                aliases TEXT NOT NULL DEFAULT '',
                producer TEXT NOT NULL DEFAULT '',
                vocalists TEXT NOT NULL DEFAULT '',
                release_year INTEGER,
                mood_tags TEXT NOT NULL DEFAULT '',
                season_tags TEXT NOT NULL DEFAULT '',
                notes TEXT NOT NULL DEFAULT ''
            );

            CREATE VIRTUAL TABLE IF NOT EXISTS songs_fts USING fts5(
                title_ko, title_ja, title_en, aliases, producer,
                content='songs',
                content_rowid='id',
                tokenize='trigram'
            );

            CREATE TRIGGER IF NOT EXISTS songs_ai AFTER INSERT ON songs BEGIN
                INSERT INTO songs_fts(rowid, title_ko, title_ja, title_en, aliases, producer)
                VALUES (new.id, new.title_ko, new.title_ja, new.title_en, new.aliases, new.producer);
            END;
            CREATE TRIGGER IF NOT EXISTS songs_ad AFTER DELETE ON songs BEGIN
                INSERT INTO songs_fts(songs_fts, rowid, title_ko, title_ja, title_en, aliases, producer)
                VALUES ('delete', old.id, old.title_ko, old.title_ja, old.title_en, old.aliases, old.producer);
            END;
            CREATE TRIGGER IF NOT EXISTS songs_au AFTER UPDATE ON songs BEGIN
                INSERT INTO songs_fts(songs_fts, rowid, title_ko, title_ja, title_en, aliases, producer)
                VALUES ('delete', old.id, old.title_ko, old.title_ja, old.title_en, old.aliases, old.producer);
                INSERT INTO songs_fts(rowid, title_ko, title_ja, title_en, aliases, producer)
                VALUES (new.id, new.title_ko, new.title_ja, new.title_en, new.aliases, new.producer);
            END;

            CREATE TABLE IF NOT EXISTS producers (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT UNIQUE NOT NULL,
                aliases TEXT NOT NULL DEFAULT '',
                notable_songs TEXT NOT NULL DEFAULT '',
                notes TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS characters (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT UNIQUE NOT NULL,
                affiliation TEXT NOT NULL DEFAULT '',
                engine TEXT NOT NULL DEFAULT '',
                is_official_crypton INTEGER NOT NULL DEFAULT 0,
                notes TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS events_media (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT UNIQUE NOT NULL,
                category TEXT NOT NULL DEFAULT '',
                description TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE IF NOT EXISTS lore_facts (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                topic TEXT UNIQUE NOT NULL,
                is_official INTEGER NOT NULL DEFAULT 1,
                fact_text TEXT NOT NULL,
                common_mistake TEXT NOT NULL DEFAULT ''
            );
            """;
        cmd.ExecuteNonQuery();
    }

    public VocaloidKbStats GetStats()
    {
        int Count(string table)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM {table}";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
        return new VocaloidKbStats(
            Count("songs"),
            Count("producers"),
            Count("characters"),
            Count("events_media"),
            Count("lore_facts"));
    }

    public void UpsertSong(
        long? vocaDbId,
        string titleKo,
        string titleJa,
        string titleEn,
        string aliases,
        string producer,
        string vocalists,
        int? releaseYear,
        string moodTags = "",
        string seasonTags = "",
        string notes = "")
    {
        using var cmd = _conn.CreateCommand();
        if (vocaDbId.HasValue)
        {
            cmd.CommandText = """
                INSERT INTO songs(vocadb_id, title_ko, title_ja, title_en, aliases, producer, vocalists, release_year, mood_tags, season_tags, notes)
                VALUES ($vid, $ko, $ja, $en, $al, $pr, $vo, $yr, $mt, $st, $nt)
                ON CONFLICT(vocadb_id) DO UPDATE SET
                    title_ko = CASE WHEN excluded.title_ko <> '' THEN excluded.title_ko ELSE songs.title_ko END,
                    title_ja = CASE WHEN excluded.title_ja <> '' THEN excluded.title_ja ELSE songs.title_ja END,
                    title_en = CASE WHEN excluded.title_en <> '' THEN excluded.title_en ELSE songs.title_en END,
                    aliases = CASE WHEN excluded.aliases <> '' THEN excluded.aliases ELSE songs.aliases END,
                    producer = CASE WHEN excluded.producer <> '' THEN excluded.producer ELSE songs.producer END,
                    vocalists = CASE WHEN excluded.vocalists <> '' THEN excluded.vocalists ELSE songs.vocalists END,
                    release_year = COALESCE(excluded.release_year, songs.release_year),
                    mood_tags = CASE WHEN excluded.mood_tags <> '' THEN excluded.mood_tags ELSE songs.mood_tags END,
                    season_tags = CASE WHEN excluded.season_tags <> '' THEN excluded.season_tags ELSE songs.season_tags END,
                    notes = CASE WHEN excluded.notes <> '' THEN excluded.notes ELSE songs.notes END
                """;
            cmd.Parameters.AddWithValue("$vid", vocaDbId.Value);
        }
        else
        {
            // Check duplicate by title_ko + producer or title_ja + producer when vocadb_id is null
            using var check = _conn.CreateCommand();
            check.CommandText = "SELECT id FROM songs WHERE (title_ja = $ja AND $ja <> '' AND producer = $pr) OR (title_ko = $ko AND $ko <> '' AND producer = $pr) LIMIT 1";
            check.Parameters.AddWithValue("$ko", titleKo);
            check.Parameters.AddWithValue("$ja", titleJa);
            check.Parameters.AddWithValue("$pr", producer);
            if (check.ExecuteScalar() is not null)
                return;

            cmd.CommandText = """
                INSERT INTO songs(vocadb_id, title_ko, title_ja, title_en, aliases, producer, vocalists, release_year, mood_tags, season_tags, notes)
                VALUES (NULL, $ko, $ja, $en, $al, $pr, $vo, $yr, $mt, $st, $nt)
                """;
        }

        cmd.Parameters.AddWithValue("$ko", titleKo ?? string.Empty);
        cmd.Parameters.AddWithValue("$ja", titleJa ?? string.Empty);
        cmd.Parameters.AddWithValue("$en", titleEn ?? string.Empty);
        cmd.Parameters.AddWithValue("$al", aliases ?? string.Empty);
        cmd.Parameters.AddWithValue("$pr", producer ?? string.Empty);
        cmd.Parameters.AddWithValue("$vo", vocalists ?? string.Empty);
        cmd.Parameters.AddWithValue("$yr", (object?)releaseYear ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$mt", moodTags ?? string.Empty);
        cmd.Parameters.AddWithValue("$st", seasonTags ?? string.Empty);
        cmd.Parameters.AddWithValue("$nt", notes ?? string.Empty);
        cmd.ExecuteNonQuery();
    }

    public int UpsertSongsBatch(IEnumerable<VocaloidSongFact> songs)
    {
        var count = 0;
        using var tx = _conn.BeginTransaction();
        foreach (var s in songs)
        {
            UpsertSong(s.VocaDbId, s.TitleKo, s.TitleJa, s.TitleEn, s.Aliases,
                s.Producer, s.Vocalists, s.ReleaseYear, s.MoodTags, s.SeasonTags, s.Notes);
            count++;
        }
        tx.Commit();
        return count;
    }

    public void UpsertProducer(string name, string aliases, string notableSongs, string notes)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO producers(name, aliases, notable_songs, notes)
            VALUES ($n, $a, $s, $nt)
            ON CONFLICT(name) DO UPDATE SET
                aliases = excluded.aliases,
                notable_songs = excluded.notable_songs,
                notes = excluded.notes
            """;
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$a", aliases);
        cmd.Parameters.AddWithValue("$s", notableSongs);
        cmd.Parameters.AddWithValue("$nt", notes);
        cmd.ExecuteNonQuery();
    }

    public void UpsertCharacter(string name, string affiliation, string engine, bool isOfficialCrypton, string notes)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO characters(name, affiliation, engine, is_official_crypton, notes)
            VALUES ($n, $a, $e, $c, $nt)
            ON CONFLICT(name) DO UPDATE SET
                affiliation = excluded.affiliation,
                engine = excluded.engine,
                is_official_crypton = excluded.is_official_crypton,
                notes = excluded.notes
            """;
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$a", affiliation);
        cmd.Parameters.AddWithValue("$e", engine);
        cmd.Parameters.AddWithValue("$c", isOfficialCrypton ? 1 : 0);
        cmd.Parameters.AddWithValue("$nt", notes);
        cmd.ExecuteNonQuery();
    }

    public void UpsertEventMedia(string name, string category, string description)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO events_media(name, category, description)
            VALUES ($n, $c, $d)
            ON CONFLICT(name) DO UPDATE SET
                category = excluded.category,
                description = excluded.description
            """;
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$c", category);
        cmd.Parameters.AddWithValue("$d", description);
        cmd.ExecuteNonQuery();
    }

    public void UpsertLoreFact(string topic, bool isOfficial, string factText, string commonMistake = "")
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO lore_facts(topic, is_official, fact_text, common_mistake)
            VALUES ($t, $o, $f, $m)
            ON CONFLICT(topic) DO UPDATE SET
                is_official = excluded.is_official,
                fact_text = excluded.fact_text,
                common_mistake = excluded.common_mistake
            """;
        cmd.Parameters.AddWithValue("$t", topic);
        cmd.Parameters.AddWithValue("$o", isOfficial ? 1 : 0);
        cmd.Parameters.AddWithValue("$f", factText);
        cmd.Parameters.AddWithValue("$m", commonMistake);
        cmd.ExecuteNonQuery();
    }

    public List<VocaloidSongFact> SearchSongs(string query, int limit = 5)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
            return [];

        var results = new List<VocaloidSongFact>();
        var seenIds = new HashSet<long>();
        var allTokens = KoreanLocalizer.ExtractSearchTokens(query);
        var longTokens = allTokens
            .Where(t => t.Length >= 3)
            .Select(t => $"\"{t.Replace("\"", string.Empty)}\"")
            .ToList();
        var shortTokens = allTokens
            .Where(t => t.Length == 2 && !IsSearchNoiseToken(t))
            .ToList();

        if (longTokens.Count > 0)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT s.id, s.vocadb_id, s.title_ko, s.title_ja, s.title_en, s.aliases, s.producer,
                       s.vocalists, s.release_year, s.mood_tags, s.season_tags, s.notes
                FROM songs_fts f
                JOIN songs s ON s.id = f.rowid
                WHERE songs_fts MATCH $q
                ORDER BY bm25(songs_fts) ASC
                LIMIT $lim
                """;
            cmd.Parameters.AddWithValue("$q", string.Join(" OR ", longTokens));
            cmd.Parameters.AddWithValue("$lim", limit);
            try
            {
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var song = ReadSong(reader);
                    if (seenIds.Add(song.Id))
                        results.Add(song);
                }
            }
            catch (SqliteException)
            {
                // FTS 테이블 미존재 등 방어
            }
        }

        // FTS5 trigram은 3글자 이상만 매칭하므로 '멜트', '소실', '러빗' 같은 2글자 곡명은 LIKE로 보완한다.
        if (results.Count < limit && shortTokens.Count > 0)
        {
            foreach (var tok in shortTokens)
            {
                if (results.Count >= limit) break;
                using var cmd = _conn.CreateCommand();
                cmd.CommandText = """
                    SELECT id, vocadb_id, title_ko, title_ja, title_en, aliases, producer,
                           vocalists, release_year, mood_tags, season_tags, notes
                    FROM songs
                    WHERE title_ko LIKE $p OR title_ja LIKE $p OR title_en LIKE $p OR aliases LIKE $p OR producer LIKE $p
                    LIMIT $lim
                    """;
                cmd.Parameters.AddWithValue("$p", $"%{tok}%");
                cmd.Parameters.AddWithValue("$lim", limit - results.Count);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var song = ReadSong(reader);
                    if (seenIds.Add(song.Id))
                        results.Add(song);
                }
            }
        }

        return results;
    }

    private static readonly HashSet<string> ShortNoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "어떤", "무슨", "이거", "저거", "그거", "노래", "제목", "뭐야", "알려", "추천",
        "하나", "정말", "진짜", "혹시", "미쿠", "믹국", "밐빵", "너는", "네가", "내가", "지금", "오늘",
    };

    private static bool IsSearchNoiseToken(string token) => ShortNoiseTokens.Contains(token);

    public List<VocaloidSongFact> SampleDiverseSongs(
        int count = 4,
        IReadOnlyCollection<string>? excludeTitles = null,
        string? moodHint = null,
        string? seasonHint = null,
        Random? rng = null)
    {
        var excluded = excludeTitles is { Count: > 0 }
            ? new HashSet<string>(excludeTitles, StringComparer.OrdinalIgnoreCase)
            : [];
        var all = new List<VocaloidSongFact>();
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, vocadb_id, title_ko, title_ja, title_en, aliases, producer,
                       vocalists, release_year, mood_tags, season_tags, notes
                FROM songs
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var song = ReadSong(reader);
                if (!excluded.Contains(song.TitleKo) && !excluded.Contains(song.TitleJa) && !excluded.Contains(song.TitleEn))
                    all.Add(song);
            }
        }

        if (all.Count == 0)
            return [];

        var random = rng ?? Random.Shared;
        return all
            .Select(s =>
            {
                var w = 1.0;
                if (!string.IsNullOrEmpty(moodHint) && s.MoodTags.Contains(moodHint, StringComparison.OrdinalIgnoreCase))
                    w += 1.5;
                if (!string.IsNullOrEmpty(seasonHint) && s.SeasonTags.Contains(seasonHint, StringComparison.OrdinalIgnoreCase))
                    w += 1.5;
                return (Song: s, Key: random.NextDouble() * w);
            })
            .OrderByDescending(x => x.Key)
            .Take(Math.Max(1, count))
            .Select(x => x.Song)
            .ToList();
    }

    public List<VocaloidProducerFact> FindMatchingProducers(string query, int limit = 3)
    {
        var results = new List<VocaloidProducerFact>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, aliases, notable_songs, notes FROM producers";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var p = new VocaloidProducerFact(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4));
            if (MatchesAnyToken(query, p.Name, p.Aliases))
            {
                results.Add(p);
                if (results.Count >= limit) break;
            }
        }
        return results;
    }

    public List<VocaloidCharacterFact> FindMatchingCharacters(string query, int limit = 3)
    {
        var results = new List<VocaloidCharacterFact>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, affiliation, engine, is_official_crypton, notes FROM characters";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var c = new VocaloidCharacterFact(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetInt32(4) != 0, reader.GetString(5));
            if (MatchesAnyToken(query, c.Name, string.Empty))
            {
                results.Add(c);
                if (results.Count >= limit) break;
            }
        }
        return results;
    }

    public List<VocaloidEventMediaFact> FindMatchingEvents(string query, int limit = 3)
    {
        var results = new List<VocaloidEventMediaFact>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, category, description FROM events_media";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var e = new VocaloidEventMediaFact(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
            if (MatchesAnyToken(query, e.Name, string.Empty))
            {
                results.Add(e);
                if (results.Count >= limit) break;
            }
        }
        return results;
    }

    public List<VocaloidLoreFact> FindMatchingLore(string query, int limit = 3)
    {
        var results = new List<VocaloidLoreFact>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT id, topic, is_official, fact_text, common_mistake FROM lore_facts";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var l = new VocaloidLoreFact(reader.GetInt64(0), reader.GetString(1), reader.GetInt32(2) != 0, reader.GetString(3), reader.GetString(4));
            if (MatchesAnyToken(query, l.Topic, l.FactText))
            {
                results.Add(l);
                if (results.Count >= limit) break;
            }
        }
        return results;
    }

    /// <summary>
    /// 발화에 보컬로이드 키워드·추천 요청이 있으면 1:1 고정 쌍 팩트 컨텍스트와 사용된 곡 제목 목록을 반환한다.
    /// </summary>
    public (string Context, List<string> UsedSongTitles) BuildKnowledgeContextWithTitles(
        string userText,
        IReadOnlyCollection<string>? excludeSongTitles = null,
        string? moodHint = null,
        string? seasonHint = null,
        Random? rng = null)
    {
        if (string.IsNullOrWhiteSpace(userText))
            return (string.Empty, []);

        var lines = new List<string>();
        var usedTitles = new List<string>();

        var hasRecommendIntent = userText.Contains("추천") || userText.Contains("좋아하는 곡") ||
                                 userText.Contains("대표곡") || userText.Contains("명곡");
        var hasMusicTopic = userText.Contains("곡") || userText.Contains("노래") ||
                            userText.Contains("보컬로이드") || userText.Contains("보카로") ||
                            userText.Contains("작곡가") || userText.Contains("프로듀서");
        var isRecommendQuery = hasRecommendIntent && hasMusicTopic;

        var selectedSongs = isRecommendQuery
            ? SampleDiverseSongs(4, excludeSongTitles, moodHint, seasonHint, rng)
            : SearchSongs(userText, 4);

        foreach (var s in selectedSongs)
        {
            lines.Add($"- {s.ToFactLine()}");
            if (!string.IsNullOrWhiteSpace(s.TitleKo)) usedTitles.Add(s.TitleKo);
            else if (!string.IsNullOrWhiteSpace(s.TitleEn)) usedTitles.Add(s.TitleEn);
            else if (!string.IsNullOrWhiteSpace(s.TitleJa)) usedTitles.Add(s.TitleJa);
        }

        foreach (var p in FindMatchingProducers(userText, 2))
        {
            var aliasPart = string.IsNullOrWhiteSpace(p.Aliases) ? string.Empty : $" (별칭: {p.Aliases})";
            lines.Add($"- 작곡가 {p.Name}{aliasPart}: 대표곡 {p.NotableSongs}. {p.Notes}");
        }

        foreach (var c in FindMatchingCharacters(userText, 2))
        {
            var tag = c.IsOfficialCrypton ? "크립톤 공식" : "파생/타 엔진";
            lines.Add($"- 캐릭터 {c.Name} [{tag}]: {c.Affiliation} / {c.Engine}. {c.Notes}");
        }

        foreach (var e in FindMatchingEvents(userText, 2))
            lines.Add($"- 이벤트/미디어 {e.Name} ({e.Category}): {e.Description}");

        foreach (var l in FindMatchingLore(userText, 2))
        {
            var kind = l.IsOfficial ? "공식 설정" : "2차 창작";
            var mistake = string.IsNullOrWhiteSpace(l.CommonMistake) ? string.Empty : $" (주의: {l.CommonMistake})";
            lines.Add($"- [{kind}] {l.Topic}: {l.FactText}{mistake}");
        }

        if (lines.Count == 0)
            return (string.Empty, []);

        var ctx = "[보컬로이드 지식 팩트 — 반드시 아래 목록에 있는 곡과 작곡가 짝만 그대로 사용하세요. 목록에 없는 곡명이나 작곡가는 절대 추측·생성하지 말고, 일본어·한자 이름은 자연스러운 한글 발음으로 옮겨 답하세요]\n" + string.Join('\n', lines);
        return (ctx, usedTitles);
    }

    public string BuildKnowledgeContext(
        string userText,
        IReadOnlyCollection<string>? excludeSongTitles = null,
        string? moodHint = null,
        string? seasonHint = null,
        Random? rng = null) =>
        BuildKnowledgeContextWithTitles(userText, excludeSongTitles, moodHint, seasonHint, rng).Context;

    private static bool MatchesAnyToken(string query, string primary, string secondary)
    {
        var q = query.ToLowerInvariant();
        foreach (var candidate in $"{primary},{secondary}".Split([',', '/', '·', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            var c = candidate.Trim().ToLowerInvariant();
            if (c.Length >= 2 && q.Contains(c, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static VocaloidSongFact ReadSong(SqliteDataReader r) => new(
        Id: r.GetInt64(0),
        VocaDbId: r.IsDBNull(1) ? null : r.GetInt64(1),
        TitleKo: r.GetString(2),
        TitleJa: r.GetString(3),
        TitleEn: r.GetString(4),
        Aliases: r.GetString(5),
        Producer: r.GetString(6),
        Vocalists: r.GetString(7),
        ReleaseYear: r.IsDBNull(8) ? null : r.GetInt32(8),
        MoodTags: r.GetString(9),
        SeasonTags: r.GetString(10),
        Notes: r.GetString(11));

    public void Dispose() => _conn.Dispose();
}
