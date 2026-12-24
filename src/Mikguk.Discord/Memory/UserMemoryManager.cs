// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Mikguk.Core.Memory;
using Mikguk.Core.Security;
using Mikguk.Core.Serialization;

namespace Mikguk.Discord.Memory;

/// <summary>
/// 전역 관계(PAD·신뢰도·별명) DB와 공간별 대화 기억 DB를 LRU 캐시 및 `SemaphoreSlim(1,1)` 락으로 격리 관리.
/// 주의: SemaphoreSlim은 재진입 불가이므로 락 획득은 `DiscordMikgukEngine` 최상위 진입점에서만 순서대로 수행한다:
///   self_lock → profile_lock → guild_shared_lock → space_lock
/// </summary>
public sealed partial class UserMemoryManager : IDisposable
{
    [GeneratedRegex(@"[^a-zA-Z0-9_-]", RegexOptions.CultureInvariant)]
    private static partial Regex SafeIdRegex();

    [GeneratedRegex(@"(?:(?<![a-zA-Z])dm(?![a-zA-Z])|디엠|개인\s*톡|개인\s*메시지)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DmMentionRegex();

    [GeneratedRegex(@"(?:다른\s*서버|타\s*서버|저쪽\s*서버|딴\s*서버)", RegexOptions.CultureInvariant)]
    private static partial Regex AnyGuildMentionRegex();

    private readonly string _baseDir;
    private readonly IEmbedderClient? _embedder;
    private readonly int _maxOpen;
    private readonly object _metaLock = new();
    private readonly LinkedList<string> _lruOrder = new();
    private readonly Dictionary<string, (LinkedListNode<string> Node, MemoryRepository Repo)> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);
    private readonly HashSet<string> _decayedProfiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> _ignoredUsers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _scopeNames = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _guildMembers = new(StringComparer.Ordinal);
    private readonly string _ignoredUsersPath;
    private readonly string _scopeRegistryPath;
    private readonly string _memberRegistryPath;

    public UserMemoryManager(string baseDir, IEmbedderClient? embedder = null, int maxOpen = 64)
    {
        _baseDir = Path.GetFullPath(baseDir);
        Directory.CreateDirectory(_baseDir);
        _embedder = embedder;
        _maxOpen = Math.Max(4, maxOpen);
        _ignoredUsersPath = Path.Combine(_baseDir, "ignored_users.json");
        _scopeRegistryPath = Path.Combine(_baseDir, "scope_registry.json");
        _memberRegistryPath = Path.Combine(_baseDir, "member_registry.json");
        LoadIgnoredUsers();
        LoadScopeRegistry();
        LoadMemberRegistry();
    }

    public string BaseDir => _baseDir;

    public static string SafeUserKey(string? userId)
    {
        var cleaned = SafeIdRegex().Replace((userId ?? string.Empty).Trim(), "_");
        if (cleaned.Length > 64)
            cleaned = cleaned[..64];
        return string.IsNullOrEmpty(cleaned) ? "unknown" : cleaned;
    }

    public static string SafeScopeKey(string? guildId) =>
        string.IsNullOrWhiteSpace(guildId) ? "dm" : $"guilds/{SafeUserKey(guildId)}";

    public static string ScopedUserKey(string userId, string? guildId) =>
        $"{SafeScopeKey(guildId)}:{SafeUserKey(userId)}";

    public string SelfDbPath => Path.Combine(_baseDir, "miku_self.db");

    public string ProfileDbPathFor(string userId)
    {
        var dir = Path.Combine(_baseDir, "global_users");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{SafeUserKey(userId)}.db");
    }

    public string GuildSharedDbPathFor(string guildId)
    {
        var dir = Path.Combine(_baseDir, SafeScopeKey(guildId));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "shared.db");
    }

    public string SpaceDbPathFor(string userId, string? guildId)
    {
        var dir = Path.Combine(_baseDir, SafeScopeKey(guildId), "users");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, $"{SafeUserKey(userId)}.db");
    }

    // --- SemaphoreSlim 락 접근자 (획득 순서: self -> profile -> guild_shared -> space) ---
    public SemaphoreSlim GetSelfLock() => GetOrCreateLock("miku:self");
    public SemaphoreSlim GetProfileLock(string userId) => GetOrCreateLock($"global:{SafeUserKey(userId)}");
    public SemaphoreSlim GetGuildSharedLock(string guildId) => GetOrCreateLock($"shared:{SafeScopeKey(guildId)}");
    public SemaphoreSlim GetSpaceLock(string userId, string? guildId) => GetOrCreateLock(ScopedUserKey(userId, guildId));

    private SemaphoreSlim GetOrCreateLock(string key)
    {
        lock (_metaLock)
        {
            if (!_locks.TryGetValue(key, out var sem))
            {
                sem = new SemaphoreSlim(1, 1);
                _locks[key] = sem;
            }
            return sem;
        }
    }

    public MemoryRepository GetSelfDb() => GetOrOpenCached("miku:self", SelfDbPath);

    public MemoryRepository GetGuildSharedDb(string guildId)
    {
        var scope = SafeScopeKey(guildId);
        return GetOrOpenCached($"shared:{scope}", GuildSharedDbPathFor(guildId));
    }

    public MemoryRepository GetProfileDb(string userId, string? sessionId = null, DateTime? now = null)
    {
        var ukey = SafeUserKey(userId);
        var cacheKey = $"global:{ukey}";
        var repo = GetOrOpenCached(cacheKey, ProfileDbPathFor(ukey));

        bool firstVisit;
        lock (_metaLock)
            firstVisit = _decayedProfiles.Add(cacheKey);

        if (firstVisit)
        {
            try { repo.ApplyMoodTimeDecay(now, sessionId); } catch { /* ignore */ }
        }
        return repo;
    }

    public MemoryRepository GetSpaceDb(string userId, string? guildId) =>
        GetOrOpenCached(ScopedUserKey(userId, guildId), SpaceDbPathFor(userId, guildId));

    /// <summary>
    /// 호출자가 이미 self_lock을 획득한 상태에서 전역 각인된(2회 이상 호출, 비혐오) 별명을 조회한다.
    /// </summary>
    public List<string> GetImprintedGlobalNicknamesUnlocked() =>
        GetSelfDb().GetNicknames()
            .Where(n => n.CallCount >= 2 && n.Stance != "dislike")
            .Select(n => n.Alias)
            .ToList();

    // --- 차단 유저 관리 ---
    public bool IsIgnored(string userId)
    {
        var key = SafeUserKey(userId);
        lock (_metaLock) return _ignoredUsers.Contains(key);
    }

    public bool IgnoreUser(string userId)
    {
        var key = SafeUserKey(userId);
        lock (_metaLock)
        {
            if (!_ignoredUsers.Add(key)) return false;
            SaveIgnoredUsers();
            return true;
        }
    }

    public bool UnignoreUser(string userId)
    {
        var key = SafeUserKey(userId);
        lock (_metaLock)
        {
            if (!_ignoredUsers.Remove(key)) return false;
            SaveIgnoredUsers();
            return true;
        }
    }

    public List<string> ListIgnoredUsers()
    {
        lock (_metaLock) return [.. _ignoredUsers.Order()];
    }

    // --- 서버 이름 매핑 ---
    public void RegisterScopeName(string? guildId, string? guildName)
    {
        if (string.IsNullOrWhiteSpace(guildId) || string.IsNullOrWhiteSpace(guildName))
            return;

        var scope = SafeScopeKey(guildId);
        var clean = SecurityGuard.SanitizeText(guildName, 60).Trim();
        if (string.IsNullOrEmpty(clean))
            return;

        lock (_metaLock)
        {
            if (_scopeNames.TryGetValue(scope, out var existing) && existing == clean)
                return;
            _scopeNames[scope] = clean;
            try
            {
                var dict = _scopeNames.ToDictionary(kv => kv.Key, kv => (object?)kv.Value);
                File.WriteAllText(_scopeRegistryPath,
                    JsonSerializer.Serialize(dict, MikgukJsonContext.Default.DictionaryStringObject));
            }
            catch { /* ignore */ }
        }
    }

    /// <summary>
    /// 사용자가 타 서버나 DM을 직접 언급한 경우에만 해당 스코프 목록을 반환한다.
    /// </summary>
    public List<(string ScopeKey, string DisplayName)> FindExplicitCrossScopes(
        string userId,
        string? currentGuildId,
        string userText)
    {
        if (string.IsNullOrWhiteSpace(userText))
            return [];

        var currentScope = SafeScopeKey(currentGuildId);
        var ukey = SafeUserKey(userId);
        var matched = new Dictionary<string, string>(StringComparer.Ordinal);

        if (currentScope != "dm" && DmMentionRegex().IsMatch(userText))
        {
            var dmDb = Path.Combine(_baseDir, "dm", "users", $"{ukey}.db");
            if (File.Exists(dmDb))
                matched["dm"] = "DM";
        }

        Dictionary<string, string> knownScopes;
        lock (_metaLock)
            knownScopes = new Dictionary<string, string>(_scopeNames, StringComparer.Ordinal);

        var guildsRoot = Path.Combine(_baseDir, "guilds");
        if (Directory.Exists(guildsRoot))
        {
            var mentionAny = AnyGuildMentionRegex().IsMatch(userText);
            foreach (var dir in Directory.GetDirectories(guildsRoot))
            {
                var gid = Path.GetFileName(dir);
                var scope = $"guilds/{gid}";
                if (scope == currentScope)
                    continue;
                if (!File.Exists(Path.Combine(dir, "users", $"{ukey}.db")))
                    continue;

                var name = knownScopes.TryGetValue(scope, out var n) ? n : $"서버({gid})";
                if (mentionAny || (!string.IsNullOrWhiteSpace(name) && userText.Contains(name, StringComparison.OrdinalIgnoreCase)))
                    matched[scope] = name;
            }
        }

        return matched.Select(kv => (kv.Key, kv.Value)).ToList();
    }

    /// <summary>
    /// 명시적으로 요청된 타 공간 DB에서 관련 기억·사실을 읽기 전용 수준으로 안전하게 가져온다.
    /// </summary>
    public string FetchCrossSpaceMemories(
        string userId,
        string? currentGuildId,
        string userText,
        int maxLines = 6)
    {
        var scopes = FindExplicitCrossScopes(userId, currentGuildId, userText);
        if (scopes.Count == 0)
            return string.Empty;

        var ukey = SafeUserKey(userId);
        var lines = new List<string>();
        foreach (var (scope, label) in scopes)
        {
            var dbPath = Path.Combine(_baseDir, scope, "users", $"{ukey}.db");
            if (!File.Exists(dbPath))
                continue;

            var repo = GetOrOpenCached($"{scope}:{ukey}", dbPath);
            foreach (var ep in repo.SearchMemories(userText, topK: 2))
            {
                var s = SecurityGuard.SanitizeMemoryLine(ep.Summary, 300);
                if (!string.IsNullOrEmpty(s))
                    lines.Add($"- [{label}] {s}");
            }
            foreach (var f in repo.ListFacts().Where(f => !MemoryRepository.IsStaleTemporaryFact(f, DateTime.Now)).Take(3))
            {
                var v = SecurityGuard.SanitizeMemoryLine(f.Value, 300);
                if (!string.IsNullOrEmpty(v))
                    lines.Add($"- [{label}] {v}");
            }
            if (lines.Count >= maxLines)
                break;
        }

        if (lines.Count == 0)
            return string.Empty;

        return "[요청된 타 공간 참고 기억 — 사용자가 직접 언급한 공간에서만 꺼내온 기억이에요]\n" +
               string.Join('\n', lines.Take(maxLines));
    }

    private static readonly string[] MemberPrivacyBlockKeywords =
    [
        "신상", "주소", "전화번호", "폰번호", "연락처", "계좌", "주민번호", "이메일", "비밀번호", "암호", "실명",
    ];

    private static readonly HashSet<string> MemberNoiseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "마스터", "미쿠", "하츠네 미쿠", "믹국", "밐빵", "믹쿠", "멤버", "유저", "봇",
    };

    private static readonly HashSet<string> PublicMemberFactCategories = new(StringComparer.OrdinalIgnoreCase)
    {
        "profile", "user_preference", "master_preference",
    };

    public void RegisterGuildMemberName(string? guildId, string? userId, string? displayName)
    {
        if (string.IsNullOrWhiteSpace(guildId) || string.IsNullOrWhiteSpace(userId) || string.IsNullOrWhiteSpace(displayName))
            return;

        var scope = SafeScopeKey(guildId);
        var ukey = SafeUserKey(userId);
        var clean = SecurityGuard.SanitizeText(displayName, 40).Trim().TrimEnd('님').Trim();
        if (clean.Length < 2 || MemberNoiseNames.Contains(clean))
            return;

        lock (_metaLock)
        {
            if (!_guildMembers.TryGetValue(scope, out var map))
            {
                map = new Dictionary<string, string>(StringComparer.Ordinal);
                _guildMembers[scope] = map;
            }
            if (map.TryGetValue(ukey, out var existing) && string.Equals(existing, clean, StringComparison.Ordinal))
                return;
            map[ukey] = clean;
            try
            {
                var root = _guildMembers.ToDictionary(
                    kv => kv.Key,
                    kv => (object?)kv.Value.ToDictionary(m => m.Key, m => (object?)m.Value));
                File.WriteAllText(_memberRegistryPath,
                    JsonSerializer.Serialize(root, MikgukJsonContext.Default.DictionaryStringObject));
            }
            catch { /* ignore */ }
        }
    }

    private void LoadMemberRegistry()
    {
        if (!File.Exists(_memberRegistryPath))
            return;
        try
        {
            var json = File.ReadAllText(_memberRegistryPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return;
            foreach (var scopeProp in doc.RootElement.EnumerateObject())
            {
                if (scopeProp.Value.ValueKind != JsonValueKind.Object)
                    continue;
                var map = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var memberProp in scopeProp.Value.EnumerateObject())
                {
                    if (memberProp.Value.ValueKind == JsonValueKind.String)
                    {
                        var val = memberProp.Value.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(val))
                            map[memberProp.Name] = val;
                    }
                }
                if (map.Count > 0)
                    _guildMembers[scopeProp.Name] = map;
            }
        }
        catch { /* ignore */ }
    }

    /// <summary>
    /// 같은 서버 내에서 대화 상대가 다른 멤버 이름을 직접 물어본 경우, 해당 멤버의 안전한 공개 프로필/취향 사실을 읽기 전용으로 조회한다.
    /// </summary>
    public string FetchSameGuildMemberMemories(
        string callerUserId,
        string? guildId,
        string userText,
        int maxMembers = 2,
        int maxFactsPerMember = 4,
        DateTime? now = null)
    {
        if (string.IsNullOrWhiteSpace(guildId) || string.IsNullOrWhiteSpace(userText))
            return string.Empty;
        if (MemberPrivacyBlockKeywords.Any(k => userText.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return string.Empty;

        var scope = SafeScopeKey(guildId);
        var callerKey = SafeUserKey(callerUserId);
        var usersDir = Path.Combine(_baseDir, scope, "users");
        if (!Directory.Exists(usersDir))
            return string.Empty;

        Dictionary<string, string> registered;
        lock (_metaLock)
        {
            registered = _guildMembers.TryGetValue(scope, out var m)
                ? new Dictionary<string, string>(m, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var current = now ?? DateTime.Now;
        var matchedBlocks = new List<string>();
        var matchedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var dbPath in Directory.GetFiles(usersDir, "*.db").OrderBy(p => p, StringComparer.Ordinal))
        {
            if (matchedBlocks.Count >= maxMembers)
                break;

            var memberKey = Path.GetFileNameWithoutExtension(dbPath);
            if (string.Equals(memberKey, callerKey, StringComparison.Ordinal))
                continue;

            registered.TryGetValue(memberKey, out var knownName);
            var matchedByRegistry = !string.IsNullOrWhiteSpace(knownName) &&
                                    knownName.Length >= 2 &&
                                    !MemberNoiseNames.Contains(knownName) &&
                                    userText.Contains(knownName, StringComparison.OrdinalIgnoreCase);

            List<SemanticFact> facts;
            try
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = dbPath,
                    Mode = SqliteOpenMode.ReadOnly,
                };
                using var conn = new SqliteConnection(builder.ToString());
                conn.Open();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT key, category, value, confidence, updated_at FROM semantic_facts ORDER BY updated_at DESC LIMIT 30";
                facts = [];
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    facts.Add(new SemanticFact(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetDouble(3),
                        reader.GetString(4)));
                }
            }
            catch
            {
                continue;
            }

            if (facts.Count == 0)
                continue;

            string? resolvedName = matchedByRegistry ? knownName : null;
            if (resolvedName is null)
            {
                // 레지스트리에 아직 없는 기존 DB도 "{이름}님은 ..." 사실에서 이름을 역추적한다.
                foreach (var f in facts)
                {
                    var match = Regex.Match(f.Value.TrimStart(), @"^([가-힣A-Za-z0-9_ ]{2,20}?)님(?:은|는|이|가|의|도|\s)");
                    if (!match.Success)
                        continue;
                    var candidate = match.Groups[1].Value.Trim();
                    if (candidate.Length >= 2 &&
                        !MemberNoiseNames.Contains(candidate) &&
                        userText.Contains(candidate, StringComparison.OrdinalIgnoreCase))
                    {
                        resolvedName = candidate;
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(resolvedName) || !matchedNames.Add(resolvedName))
                continue;

            var factLines = new List<string>();
            var seenVals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in facts)
            {
                if (!PublicMemberFactCategories.Contains(f.Category))
                    continue;
                if (MemoryRepository.IsStaleTemporaryFact(f, current))
                    continue;
                if (MemberPrivacyBlockKeywords.Any(k => f.Value.Contains(k, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var val = SecurityGuard.SanitizeMemoryLine(f.Value, 220);
                if (string.IsNullOrWhiteSpace(val) || !seenVals.Add(val))
                    continue;
                factLines.Add(val);
                if (factLines.Count >= maxFactsPerMember)
                    break;
            }

            if (factLines.Count > 0)
            {
                matchedBlocks.Add($"- {resolvedName}님: {string.Join(" / ", factLines)}");
            }
        }

        if (matchedBlocks.Count == 0)
            return string.Empty;

        return "[같은 서버 멤버 참고 기억 — 질문에 나온 사람은 지금 같은 서버에 있는 멤버입니다. 다른 뜻(단어·역사 인물 등)으로 돌리거나 모른다고 하지 말고, 아래 공개 프로필·취향만으로 바로 아는 멤버처럼 친근하게 답하세요. 신상·민감정보나 다른 서버 정보는 절대 추측하지 마세요]\n" +
               string.Join('\n', matchedBlocks);
    }

    public bool ResetUserMemory(string userId, string? guildId = null, bool includeGlobal = false)
    {
        var ukey = SafeUserKey(userId);
        var scopedKey = ScopedUserKey(userId, guildId);
        var keys = includeGlobal ? new[] { $"global:{ukey}", scopedKey } : new[] { scopedKey };
        lock (_metaLock)
        {
            foreach (var key in keys)
            {
                if (_cache.TryGetValue(key, out var entry))
                {
                    _lruOrder.Remove(entry.Node);
                    _cache.Remove(key);
                    try { entry.Repo.Dispose(); } catch { /* ignore */ }
                }
            }
            if (includeGlobal)
                _decayedProfiles.Remove($"global:{ukey}");
        }

        var removed = false;
        var spacePath = SpaceDbPathFor(userId, guildId);
        if (File.Exists(spacePath))
        {
            File.Delete(spacePath);
            removed = true;
        }
        if (includeGlobal)
        {
            var profilePath = ProfileDbPathFor(userId);
            if (File.Exists(profilePath))
            {
                File.Delete(profilePath);
                removed = true;
            }
        }
        return removed;
    }

    private MemoryRepository GetOrOpenCached(string cacheKey, string dbPath)
    {
        lock (_metaLock)
        {
            if (_cache.TryGetValue(cacheKey, out var existing))
            {
                _lruOrder.Remove(existing.Node);
                _lruOrder.AddLast(existing.Node);
                return existing.Repo;
            }

            while (_cache.Count >= _maxOpen && _lruOrder.First is { } oldest)
            {
                var evictKey = oldest.Value;
                _lruOrder.RemoveFirst();
                if (_cache.Remove(evictKey, out var evicted))
                {
                    try { evicted.Repo.Dispose(); } catch { /* ignore */ }
                }
            }

            var repo = new MemoryRepository(dbPath, _embedder);
            var node = _lruOrder.AddLast(cacheKey);
            _cache[cacheKey] = (node, repo);
            return repo;
        }
    }

    private void LoadIgnoredUsers()
    {
        if (!File.Exists(_ignoredUsersPath)) return;
        try
        {
            var json = File.ReadAllText(_ignoredUsersPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(el.GetString()))
                        _ignoredUsers.Add(SafeUserKey(el.GetString()));
                }
            }
        }
        catch { /* ignore */ }
    }

    private void SaveIgnoredUsers()
    {
        try
        {
            var arr = new System.Text.Json.Nodes.JsonArray();
            foreach (var u in _ignoredUsers.Order())
                arr.Add(System.Text.Json.Nodes.JsonValue.Create(u));
            File.WriteAllText(_ignoredUsersPath, arr.ToJsonString());
        }
        catch { /* ignore */ }
    }

    private void LoadScopeRegistry()
    {
        if (!File.Exists(_scopeRegistryPath)) return;
        try
        {
            var json = File.ReadAllText(_scopeRegistryPath);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(prop.Value.GetString()))
                        _scopeNames[prop.Name] = prop.Value.GetString()!;
                }
            }
        }
        catch { /* ignore */ }
    }

    public void Dispose()
    {
        lock (_metaLock)
        {
            foreach (var (_, entry) in _cache)
            {
                try { entry.Repo.Dispose(); } catch { /* ignore */ }
            }
            _cache.Clear();
            _lruOrder.Clear();
        }
    }
}
