// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Mikguk.Core.Config;
using Mikguk.Core.Inference;
using Mikguk.Core.Memory;
using Mikguk.Core.Summarization;
using Mikguk.Discord.Bot;
using Mikguk.Discord.Engine;
using Mikguk.Discord.Memory;
using Mikguk.Discord.Workers;

namespace Mikguk.Tests;

public sealed class DiscordParityTests : IDisposable
{
    private readonly string _tempDir;

    public DiscordParityTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mikguk_parity_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class MockLlmClient(string reply = "[기쁨] 네, 알겠어요!") : ILlmClient
    {
        public ChatCompletionRequest? LastRequest { get; private set; }

        public Task<ChatCompletionResult> ChatAsync(ChatCompletionRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(new ChatCompletionResult(reply, "mock", 5, 10, 10, [], new ChatCompletionResponse()));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["mock"]);
    }

    [Fact]
    public void ExtractKeywordSearchQuery_StripsTriggersAndFillers()
    {
        Assert.Equal("경북대 정문 죽집", DiscordMikgukEngine.ExtractKeywordSearchQuery("검색: 경북대 정문 죽집"));
        Assert.Equal("하츠네 미쿠 콘서트", DiscordMikgukEngine.ExtractKeywordSearchQuery("미쿠야 혹시 하츠네 미쿠 콘서트 좀 찾아줘!"));
        Assert.Null(DiscordMikgukEngine.ExtractKeywordSearchQuery("오늘 기분이 너무 좋아요"));
    }

    [Fact]
    public void GlobalRelationAndCrossSpaceMemory_InjectedCorrectly()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "mem"));
        memory.RegisterScopeName("g1", "개발서버");
        memory.RegisterScopeName("g2", "게임서버");

        // 전역 취향 & 2계층 별명
        var selfDb = memory.GetSelfDb();
        selfDb.UpsertFact("miku:drink", "miku_preference", "미쿠는 따뜻한 유자차를 좋아해요.");
        selfDb.RegisterNickname("파공주", stance: "cute", initialCount: 3);

        var profileDb = memory.GetProfileDb("u1");
        var relCtx = DiscordMikgukEngine.BuildGlobalRelationContext(profileDb, selfDb, "파공주 안녕!", "철수님");
        Assert.Contains("유자차", relCtx);
        Assert.Contains("파공주", relCtx);

        // DM 기억 저장 후 서버 g1에서 명시적 호출
        var dmDb = memory.GetSpaceDb("u1", null);
        dmDb.UpsertFact("dm:secret", "memo", "철수님은 디엠에서 고양이 나비 이야기를 했어요.");

        var crossScopes = memory.FindExplicitCrossScopes("u1", "g1", "디엠에서 얘기했던 고양이 기억나?");
        Assert.Contains(crossScopes, s => s.ScopeKey == "dm");

        var crossText = memory.FetchCrossSpaceMemories("u1", "g1", "디엠에서 얘기했던 고양이 기억나?");
        Assert.Contains("나비", crossText);

        // 디엠 언급 없으면 타 공간 기억 누출 금지
        Assert.Empty(memory.FetchCrossSpaceMemories("u1", "g1", "오늘 점심 뭐 먹지?"));
    }

    [Fact]
    public void RateLimiterAndChannelBuffer_EnforceLimitsAndStalePruning()
    {
        var limiter = new UserRateLimiter(maxPerMinute: 2, channelCooldownSec: 1.0);
        Assert.True(limiter.CheckAndRecord("u1", "c1", nowSec: 0).Allowed);
        Assert.False(limiter.CheckAndRecord("u1", "c1", nowSec: 0.5).Allowed);
        Assert.True(limiter.CheckAndRecord("u1", "c1", nowSec: 2.0).Allowed);
        Assert.False(limiter.CheckAndRecord("u1", "c1", nowSec: 5.0).Allowed); // 분당 2회 초과
        Assert.True(limiter.CheckAndRecord("u1", "c1", nowSec: 65.0).Allowed);

        var buf = new ChannelContextBuffer(maxLen: 4, staleTimeoutSec: 60.0);
        var t0 = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        buf.Append("c1", "g1", "context", "철수", "안녕", now: t0);
        Assert.Single(buf.GetRecentItems("c1", "g1", now: t0.AddSeconds(10)));
        Assert.Empty(buf.GetRecentItems("c1", "g1", now: t0.AddSeconds(120)));
    }

    [Fact]
    public void DiscordMessageHelpers_CleanMentionsAndSplitChunks()
    {
        var cleaned = DiscordMessageHelpers.CleanMessageMentions(
            "<@111> 안녕! <@222>랑 얘기 중이었어",
            botUserId: 111,
            mentionMap: new Dictionary<ulong, string> { [111] = "미쿠", [222] = "철수" });
        Assert.Equal("안녕! @철수랑 얘기 중이었어", cleaned);

        var longText = string.Join('\n', Enumerable.Range(1, 100).Select(i => new string('가', 30)));
        var chunks = DiscordMessageHelpers.SplitDiscordChunks(longText, limit: 500);
        Assert.True(chunks.Count > 1);
        Assert.All(chunks, c => Assert.True(c.Length <= 500));
    }

    [Fact]
    public async Task Engine_AutoEnqueuesSummaryAfterThreshold()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "auto"));
        var jobs = new List<SummaryJob>();
        var engine = new DiscordMikgukEngine(
            new MockLlmClient(),
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            Path.Combine(_tempDir, "rlhf"),
            enqueueSummary: job => jobs.Add(job),
            summarizeEveryTurns: 2);

        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "철수", "c1", "g1", "테스트", "첫 번째 말", IsMaster: true));
        Assert.Empty(jobs);

        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "철수", "c1", "g1", "테스트", "두 번째 말", IsMaster: true));
        Assert.Single(jobs);
    }

    [Fact]
    public async Task Engine_IsolatesUserTranscriptsAndFlushesSummariesToDb()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "iso"));
        const string summaryJson = """
            {"episodic_summary":"철수님이 강아지 이야기를 했어요.","emotion_tag":"기쁨","importance_score":0.8,"facts":[],"nicknames":[],"mood_appraisal":{"trust_delta":0,"valence_delta":0,"arousal_delta":0,"dominance_delta":0,"reason":""}}
            """;
        var mock = new MockLlmClient(summaryJson);
        var engine = new DiscordMikgukEngine(
            mock,
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            Path.Combine(_tempDir, "rlhf"));

        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "철수", "c1", "g1", "테스트", "우리 강아지 이름은 뽀삐야"));
        await engine.HandleTurnAsync(new DiscordTurnRequest("u2", "영희", "c1", "g1", "테스트", "나는 라면 좋아해"));

        // FlushPendingSummariesAsync가 실제로 DB에 저장해야 함
        await engine.FlushPendingSummariesAsync();
        Assert.True(memory.GetSpaceDb("u1", "g1").GetStats().EpisodicMemories >= 1);
        Assert.True(memory.GetSpaceDb("u2", "g1").GetStats().EpisodicMemories >= 1);
    }

    private sealed class CountingHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(responder(request));
        }
    }

    [Fact]
    public async Task EmbedderClient_BacksOffWhenConfiguredModelUnloadedOrFails()
    {
        var handler = new CountingHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/models"))
            {
                const string json = """{"data":[{"id":"kure-v1","status":{"value":"unloaded"}}]}""";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
        });

        using var http = new HttpClient(handler);
        using var client = new EmbedderClient("http://localhost:1234/v1", "key", model: "kure-v1", httpClient: http);

        Assert.Null(await client.EmbedAsync("테스트 문장 1"));
        Assert.Equal(1, handler.CallCount);

        // 30초 백오프 중에는 재호출하지 않아야 함
        Assert.Null(await client.EmbedAsync("테스트 문장 2"));
        Assert.Equal(1, handler.CallCount);

        client.ResetDiscovery();
        Assert.Null(await client.EmbedAsync("테스트 문장 3"));
        Assert.Equal(2, handler.CallCount);
    }

    [Fact]
    public async Task Engine_ResetUserMemoryAsync_ClearsDbAndInMemoryTranscript()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "reset"));
        var mock = new MockLlmClient("[기쁨] 알겠어요!");
        var engine = new DiscordMikgukEngine(
            mock,
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            Path.Combine(_tempDir, "rlhf_reset"));

        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "철수", "c1", "g1", "테스트", "기억해줘 내 비밀번호는 사과야"));
        Assert.True(File.Exists(memory.SpaceDbPathFor("u1", "g1")));

        var removed = await engine.ResetUserMemoryAsync("u1", "g1", includeGlobal: false);
        Assert.True(removed);
        Assert.False(File.Exists(memory.SpaceDbPathFor("u1", "g1")));

        // 초기화 후 새 턴에는 이전 대화("사과")가 히스토리로 전달되지 않아야 함
        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "철수", "c1", "g1", "테스트", "안녕"));
        Assert.DoesNotContain(mock.LastRequest!.Messages, m => m.GetTextContent().Contains("사과"));
    }

    [Fact]
    public void Engine_BotMessageTrackingAndRlhfChosenRecorded()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "rlhf_mem"));
        var rlhfDir = Path.Combine(_tempDir, "rlhf_logs");
        var engine = new DiscordMikgukEngine(
            new MockLlmClient(),
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            rlhfDir);

        engine.RecordBotMessage("chan1", 999888777UL, 42);
        Assert.True(engine.TryGetLastBotMessage("chan1", out var msgId, out var logId));
        Assert.Equal(999888777UL, msgId);
        Assert.Equal(42, logId);
        Assert.True(engine.TryGetLogIdByMessage(999888777UL, out var mapped));
        Assert.Equal(42, mapped);

        engine.AppendRlhfFeedback(42, "732456", "bad", "환각", chosen: "[기쁨] 정답입니다!", discordMessageId: "999888777");
        var line = File.ReadAllText(Path.Combine(rlhfDir, "rlhf_feedback.jsonl"));
        Assert.Contains("\"chosen\"", line);
        Assert.Contains("999888777", line);
    }

    [Fact]
    public void WeatherSearchAndTimeSensitiveGuards_MatchExpectedBehavior()
    {
        // 기상특보는 온도 조회(wttr.in)에서 제외하고 웹 검색으로 보냄
        Assert.Null(DiscordMikgukEngine.TryExtractWeatherLocation("믹국아 지금 기상특보 현황을 알려 줘"));
        Assert.Equal("대구", DiscordMikgukEngine.TryExtractWeatherLocation("믹국아 지금 대구 날씨는?"));

        // "검색해서 알려줘" 같은 빈 검색 지시 및 반문형 재검색 요청은 자체 검색어 추출에서 제외하고 직전 발화로 폴백
        Assert.True(DiscordMikgukEngine.IsBareSearchFollowup("검색해서 알려줘"));
        Assert.Null(DiscordMikgukEngine.ExtractKeywordSearchQuery("검색해서 알려줘"));
        Assert.True(DiscordMikgukEngine.IsBareSearchFollowup("믹국아 너 나이조차 공식 설정에도 안 부합하잖아 다시 찾아봐"));
        Assert.Null(DiscordMikgukEngine.ExtractKeywordSearchQuery("믹국아 너 나이조차 공식 설정에도 안 부합하잖아 다시 찾아봐"));
        Assert.Equal("테토 나이랑 미쿠 나이", DiscordMikgukEngine.NormalizeFallbackSearchQuery("믹국아 테토 나이랑 미쿠 나이를 다시 곰곰히 생각해서 답해"));
        Assert.Null(DiscordMikgukEngine.NormalizeFallbackSearchQuery("이제 되려나"));
        Assert.Null(DiscordMikgukEngine.NormalizeFallbackSearchQuery("진짜인가?"));

        // 시점성 질문 감지
        Assert.True(DiscordMikgukEngine.IsTimeSensitiveQuery("유희왕 카드게임 ocg 27년 1월 적용 금제에 대한 총평을해줘"));
        Assert.True(DiscordMikgukEngine.IsTimeSensitiveQuery("믹국아 와우 한밤2시즌 맹독심연 막넴 신화난이도에서 냉죽 vs 부죽 dps"));
        Assert.True(DiscordMikgukEngine.IsTimeSensitiveQuery("믹국아 방금 충남 지진 속보 떴어?"));
        Assert.False(DiscordMikgukEngine.IsTimeSensitiveQuery("믹국아 안녕 오늘 뭐해"));

        // 연속 반복 감탄사("에이,", "에헤헤," 등) 제거
        Assert.Equal("에이", DiscordMikgukEngine.ExtractTicOpener("에이, 마스터! 괜찮아요."));
        Assert.Equal("마스터! 괜찮아요.", DiscordMikgukEngine.TrimRepeatedOpener("에이, 마스터! 괜찮아요.", "에이"));
        Assert.Equal("에이, 마스터! 괜찮아요.", DiscordMikgukEngine.TrimRepeatedOpener("에이, 마스터! 괜찮아요.", "에헤헤"));
        Assert.Equal("에헤헤, 고마워요!", DiscordMikgukEngine.TrimRepeatedOpener("에헤헤, 고마워요!", (string?)null));
    }

    [Fact]
    public void UserMemoryManager_FetchSameGuildMemberMemories_WorksAndRespectsPrivacy()
    {
        var memDir = Path.Combine(_tempDir, "guild_mem_test");
        using var mgr = new UserMemoryManager(memDir);
        var otherDb = mgr.GetSpaceDb("257843850452795395", "g1");
        otherDb.UpsertFact("profile:instrument", "profile", "짯배님은 베이스와 기타를 연주하는 사람이에요.");
        otherDb.UpsertFact("schedule:exam", "schedule", "짯배님은 내일 시험을 봐요.");

        // 같은 서버에서 질문 시 공개 프로필은 조회되고 일회성 일정은 제외됨
        var found = mgr.FetchSameGuildMemberMemories("732456", "g1", "믹국아 짯배는 뭐하는 사람이야?");
        Assert.Contains("베이스와 기타", found);
        Assert.DoesNotContain("내일 시험", found);

        // 신상 질문이나 다른 서버에서는 차단됨
        Assert.Equal(string.Empty, mgr.FetchSameGuildMemberMemories("732456", "g1", "짯배 신상 털어줘"));
        Assert.Equal(string.Empty, mgr.FetchSameGuildMemberMemories("732456", "g2", "믹국아 짯배는 뭐하는 사람이야?"));
    }

    private sealed class FakeRouterHandler : HttpMessageHandler
    {
        public Dictionary<string, string> States { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Calls { get; } = [];
        public HashSet<string> FailLoadModels { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, int> LoadingPollsRemaining { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Get && path.EndsWith("/models", StringComparison.OrdinalIgnoreCase))
            {
                var items = States.Select(kv =>
                {
                    var st = kv.Value;
                    if (st == "loading" && LoadingPollsRemaining.TryGetValue(kv.Key, out var left))
                    {
                        if (left <= 0)
                        {
                            st = "loaded";
                            States[kv.Key] = "loaded";
                            LoadingPollsRemaining.Remove(kv.Key);
                        }
                        else
                        {
                            LoadingPollsRemaining[kv.Key] = left - 1;
                        }
                    }
                    return $"{{\"id\":\"{kv.Key}\",\"status\":{{\"value\":\"{st}\"}}}}";
                });
                var json = $"{{\"data\":[{string.Join(',', items)}]}}";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
                };
            }

            var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            var model = doc.RootElement.TryGetProperty("model", out var prop) ? prop.GetString() ?? "" : "";

            if (request.Method == HttpMethod.Post && path.EndsWith("/models/load", StringComparison.OrdinalIgnoreCase))
            {
                Calls.Add($"load:{model}");
                if (FailLoadModels.Contains(model))
                {
                    return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError);
                }
                States[model] = LoadingPollsRemaining.ContainsKey(model) ? "loading" : "loaded";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            }

            if (request.Method == HttpMethod.Post && path.EndsWith("/models/unload", StringComparison.OrdinalIgnoreCase))
            {
                Calls.Add($"unload:{model}");
                States[model] = "unloaded";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            }

            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        }
    }

    [Fact]
    public async Task LlamaRouterController_LoadAndUnloadWithEmbed_Parity()
    {
        var handler = new FakeRouterHandler();
        handler.States["mikguk-e4b-v1-ivory"] = "loaded";
        handler.States["mikguk-pulse-v2-cornsilk"] = "unloaded";
        handler.States["kure-v1"] = "unloaded";

        using var http = new HttpClient(handler);
        using var ctrl = new LlamaRouterController(
            baseUrl: "http://localhost:1234/v1",
            apiKey: "lm-studio",
            stateFilePath: Path.Combine(_tempDir, "active_model_embed.json"),
            embedModelId: "kure-v1",
            httpClient: http);

        var loadRes = await ctrl.LoadModelWithEmbedAsync("mikguk-pulse-v2-cornsilk");
        Assert.Equal("mikguk-pulse-v2-cornsilk", loadRes.Model);
        Assert.False(loadRes.AlreadyLoaded);
        Assert.True(loadRes.EmbedLoaded);
        Assert.Equal(["mikguk-e4b-v1-ivory"], loadRes.Unloaded);
        Assert.Equal("loaded", handler.States["mikguk-pulse-v2-cornsilk"]);
        Assert.Equal("loaded", handler.States["kure-v1"]);
        Assert.Equal("unloaded", handler.States["mikguk-e4b-v1-ivory"]);

        var status = await ctrl.FormatStatusAsync();
        Assert.Contains("`mikguk-pulse-v2-cornsilk` (채팅): `loaded`", status);
        Assert.Contains("`kure-v1` (임베딩): `loaded`", status);

        var unloadedChatOnly = await ctrl.UnloadChatModelsAsync(includeEmbed: false);
        Assert.Equal(["mikguk-pulse-v2-cornsilk"], unloadedChatOnly);
        Assert.Equal("loaded", handler.States["kure-v1"]);

        handler.States["mikguk-pulse-v2-cornsilk"] = "loaded";
        var unloadedAll = await ctrl.UnloadChatModelsAsync(includeEmbed: true);
        Assert.Contains("mikguk-pulse-v2-cornsilk", unloadedAll);
        Assert.Contains("kure-v1", unloadedAll);
        Assert.Equal("unloaded", handler.States["mikguk-pulse-v2-cornsilk"]);
        Assert.Equal("unloaded", handler.States["kure-v1"]);
    }

    [Fact]
    public async Task LlamaRouterController_SwitchModel_PollsAndRollsBackOnFailure()
    {
        var statePath = Path.Combine(_tempDir, "active_model_switch.json");
        var handler = new FakeRouterHandler();
        handler.States["mikguk-e4b-v1-ivory"] = "loaded";
        handler.States["mikguk-pulse-v2-cornsilk"] = "unloaded";
        handler.States["kure-v1"] = "unloaded";
        handler.LoadingPollsRemaining["mikguk-pulse-v2-cornsilk"] = 2;

        using var http = new HttpClient(handler);
        using var ctrl = new LlamaRouterController(
            baseUrl: "http://localhost:1234/v1",
            apiKey: "",
            stateFilePath: statePath,
            embedModelId: "kure-v1",
            httpClient: http);

        var missingRes = await ctrl.SwitchModelAsync(
            "non-existent-model",
            currentModel: "mikguk-e4b-v1-ivory",
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.False(missingRes.Success);
        Assert.Contains("등록되어 있지 않아요", missingRes.Message);

        var okRes = await ctrl.SwitchModelAsync(
            "mikguk-pulse-v2-cornsilk",
            currentModel: "mikguk-e4b-v1-ivory",
            waitTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.True(okRes.Success);
        Assert.Equal("mikguk-pulse-v2-cornsilk", okRes.ActiveModel);
        Assert.True(okRes.EmbedLoaded);
        Assert.Equal(["mikguk-e4b-v1-ivory"], okRes.PreviousModels);
        Assert.Equal("mikguk-pulse-v2-cornsilk", ctrl.ReadActiveModelState());

        // 다음 전환에서 대상 모델 로드 실패 → 직전 모델(mikguk-pulse-v2-cornsilk)로 롤백되어야 함
        handler.FailLoadModels.Add("mikguk-e4b-v1-ivory");
        var failRes = await ctrl.SwitchModelAsync(
            "mikguk-e4b-v1-ivory",
            currentModel: "mikguk-pulse-v2-cornsilk",
            waitTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.False(failRes.Success);
        Assert.Equal("mikguk-pulse-v2-cornsilk", failRes.RolledBackModel);
        Assert.Equal("loaded", handler.States["mikguk-pulse-v2-cornsilk"]);
    }

    [Fact]
    public void MemoryRepository_ExpiresStaleTemporaryFactsAcrossAllCategories()
    {
        var dbPath = Path.Combine(_tempDir, "stale_facts.db");
        using var repo = new MemoryRepository(dbPath);
        var now = new DateTime(2026, 12, 20, 18, 25, 0);

        repo.UpsertFact("master_preference:food", "master_preference", "마스터는 감자가 많이 남아서 오늘 메뉴로 볶음밥을 드세요.");
        repo.UpsertFact("profile:location", "profile", "마스터는 친구들과 부산 여행 중이에요.");
        repo.UpsertFact("master_preference:music", "master_preference", "마스터는 신나는 노래를 좋아해요.");
        repo.UpsertFact("schedule:exam", "schedule", "마스터는 내일 시험을 봐요.");

        // 과거 updated_at 직접 주입
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE semantic_facts SET updated_at = '2026-12-12T19:39:28' WHERE key = 'master_preference:food';
                UPDATE semantic_facts SET updated_at = '2026-11-28T04:01:04' WHERE key = 'profile:location';
                UPDATE semantic_facts SET updated_at = '2026-11-30T10:00:00' WHERE key = 'master_preference:music';
                UPDATE semantic_facts SET updated_at = '2026-12-15T18:55:00' WHERE key = 'schedule:exam';
                """;
            cmd.ExecuteNonQuery();
        }

        var ctx = repo.BuildMemoryContext("저녁 뭐 먹을까?", new ConversationContext("s1"), now: now);
        Assert.DoesNotContain("감자", ctx);
        Assert.DoesNotContain("볶음밥", ctx);
        Assert.DoesNotContain("부산 여행", ctx);
        Assert.DoesNotContain("시험", ctx);
        Assert.Contains("신나는 노래", ctx);
    }

    [Fact]
    public async Task Engine_SharesChannelContextAcrossMembersInSameChannel()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "shared_ctx"));
        var mock = new MockLlmClient("[기쁨] 볶음밥 어때요?");
        var engine = new DiscordMikgukEngine(
            mock,
            new PersonaConfig { SystemPrompt = "미쿠", Master = new MasterInfo { DiscordId = "u1" } },
            memory,
            "mock",
            Path.Combine(_tempDir, "rlhf_shared"));

        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "아렌이", "c1", "g1", "테스트", "저녁 뭐 먹을까?", IsMaster: true));
        engine.RecordPassiveMessage("c1", "g1", "짯배", "얘가 맥락 읽을 수 있을까?", userId: "u2", isMaster: false);
        await engine.HandleTurnAsync(new DiscordTurnRequest("u2", "짯배", "c1", "g1", "테스트", "미쿠야 저번에 추천했던걸로 돌려막지마", IsMaster: false));

        var msgs = mock.LastRequest!.Messages;
        Assert.Contains(msgs, m => m.Role == "user" && m.GetTextContent() == "[마스터]: 저녁 뭐 먹을까?");
        Assert.Contains(msgs, m => m.Role == "assistant" && m.GetTextContent().Contains("볶음밥 어때요?"));
        Assert.Contains(msgs, m => m.Role == "user" && m.GetTextContent() == "[짯배님]: 얘가 맥락 읽을 수 있을까?");
        Assert.Contains("[짯배님]: 미쿠야 저번에 추천했던걸로 돌려막지마", msgs[^1].GetTextContent());
    }

    private sealed class EmptySearchProvider : Mikguk.Core.Tools.IWebSearchProvider
    {
        public string ProviderName => "mock-empty";
        public Task<Mikguk.Core.Tools.WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default) =>
            Task.FromResult(new Mikguk.Core.Tools.WebSearchResult { Query = query, Results = [] });
    }

    [Fact]
    public async Task SessionSummarizer_BlocksCrossSpeakerFactsAndAllowsUserPreference()
    {
        using var repo = new MemoryRepository(Path.Combine(_tempDir, "cross_speaker.db"));
        var parsed = new SummaryJsonResult
        {
            EpisodicSummary = "짯배님이 기타 이야기를 하셨어요.",
            EmotionTag = "기쁨",
            ImportanceScore = 0.6,
            Facts =
            [
                new SummaryFactItem { Key = "profile:bad1", Category = "profile", Value = "마스터는 부산에 살아요." },
                new SummaryFactItem { Key = "profile:bad2", Category = "profile", Value = "철수님은 야구를 좋아해요." },
                new SummaryFactItem { Key = "user_preference:music", Category = "user_preference", Value = "짯배님은 기타 연주를 좋아해요." },
            ],
        };

        var res = await SessionSummarizer.StoreSummaryAsync(
            repo, "s1", parsed, "기타 연주 좋아해", injectionDetected: false, nextIdx: 2,
            callerLabel: "짯배님", isGuildChannel: true);

        Assert.Equal(1, res.FactsSaved);
        var facts = repo.ListFacts();
        Assert.Single(facts);
        Assert.Equal("user_preference:music", facts[0].Key);
    }

    [Fact]
    public async Task Engine_LocalizesMasterLeakForNonMasterAndGuidesEmptySearch()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "nonmaster_guard"));
        var mock = new MockLlmClient("[기쁨] 마스터, 반가워요!");
        var engine = new DiscordMikgukEngine(
            mock,
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            Path.Combine(_tempDir, "rlhf_guard"),
            searchProvider: new EmptySearchProvider());

        var reply = await engine.HandleTurnAsync(new DiscordTurnRequest(
            "u2", "짯배", "c1", "g1", "테스트", "오늘 날씨 검색해줘", IsMaster: false));

        Assert.Contains("짯배님", reply.ReplyText);
        Assert.DoesNotContain("마스터", reply.ReplyText);

        var lastUserMsg = mock.LastRequest!.Messages[^1].GetTextContent();
        Assert.Contains("[현재 대화 공간]", lastUserMsg);
        Assert.Contains("마스터 아님 — 절대 마스터라고 부르지 마세요", lastUserMsg);
        Assert.Contains("검색 결과를 찾지 못했어요", lastUserMsg);
    }

    [Fact]
    public async Task Engine_RlhfFeedbackSyncsToSqliteAndIncludesDpoFields()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "rlhf_sync"));
        var rlhfDir = Path.Combine(_tempDir, "rlhf_sync_logs");
        var engine = new DiscordMikgukEngine(
            new MockLlmClient("[기쁨] 테스트 답변이에요."),
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            rlhfDir);

        var reply = await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "아렌이", "c1", "g1", "테스트", "안녕", IsMaster: true));
        engine.AppendRlhfFeedback(reply.LogId, "u1", "bad", "틀린 답변", source: "reaction");

        var jsonl = File.ReadAllText(Path.Combine(rlhfDir, "rlhf_feedback.jsonl"));
        Assert.Contains("\"rejected\"", jsonl);
        Assert.Contains("테스트 답변이에요.", jsonl);
        Assert.Contains("\"reaction\"", jsonl);

        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={memory.SpaceDbPathFor("u1", "g1")}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT feedback_flag FROM raw_logs WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", reply.LogId);
        Assert.Equal("bad", cmd.ExecuteScalar()?.ToString());
    }

    private sealed class RecordingSearchProvider : Mikguk.Core.Tools.IWebSearchProvider
    {
        public string ProviderName => "mock-recording";
        public List<string> Queries { get; } = [];

        public Task<Mikguk.Core.Tools.WebSearchResult> SearchAsync(string query, int maxResults = 5, CancellationToken ct = default)
        {
            Queries.Add(query);
            return Task.FromResult(new Mikguk.Core.Tools.WebSearchResult
            {
                Query = query,
                Results =
                [
                    new Mikguk.Core.Tools.WebSearchItem
                    {
                        Title = "카사네 테토 공식 프로필",
                        Snippet = "카사네 테토는 키메라 31세, 하츠네 미쿠는 16세 설정이다.",
                    },
                ],
            });
        }
    }

    [Fact]
    public async Task Engine_FollowupComplaintSearch_FallsBackToNormalizedPriorTopicAndKeepsKb()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "followup_kb_mem"));
        var vkbPath = Path.Combine(_tempDir, "followup_vkb.db");
        using var vkb = new VocaloidKnowledgeRepository(vkbPath, readOnly: false);
        Mikguk.Core.Knowledge.VocaloidKbSeeder.SeedAll(vkb);

        var mock = new MockLlmClient("[장난] 확인했어요!");
        var search = new RecordingSearchProvider();
        var engine = new DiscordMikgukEngine(
            mock,
            new PersonaConfig { SystemPrompt = "미쿠" },
            memory,
            "mock",
            Path.Combine(_tempDir, "followup_rlhf"),
            vocaloidKb: vkb,
            searchProvider: search);

        await engine.HandleTurnAsync(new DiscordTurnRequest(
            "u1", "플랑도르", "c1", "g1", "테스트", "믹국아 테토 나이랑 미쿠 나이를 다시 곰곰히 생각해서 답해"));
        await engine.HandleTurnAsync(new DiscordTurnRequest(
            "u1", "플랑도르", "c1", "g1", "테스트", "믹국아 너 나이조차 공식 설정에도 안 부합하잖아 다시 찾아봐"));

        Assert.Single(search.Queries);
        Assert.Contains("테토", search.Queries[0]);
        Assert.DoesNotContain("부합하잖아", search.Queries[0]);

        var lastPayload = mock.LastRequest!.Messages[^1].GetTextContent();
        Assert.Contains("31세", lastPayload);
        Assert.Contains("16세", lastPayload);
        Assert.Contains("실시간 웹 검색 결과", lastPayload);
    }

    [Fact]
    public async Task Engine_EnforcesPersonaForbiddenPhrases()
    {
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "forbidden_mem"));
        var persona = new PersonaConfig
        {
            SystemPrompt = "미쿠",
            ForbiddenPhrases = ["테토 씨", "추천드려요", "데이터베이스"],
        };

        // 1) '테토 씨', '추천드려요'는 자연스럽게 순화 치환
        var softEngine = new DiscordMikgukEngine(
            new MockLlmClient("[기쁨] 테토 씨 노래도 정말 좋고 이 곡을 추천드려요!"),
            persona,
            memory,
            "mock",
            Path.Combine(_tempDir, "forbidden_rlhf_1"));
        var softReply = await softEngine.HandleTurnAsync(new DiscordTurnRequest("u1", "플랑도르", "c1", "g1", "테스트", "노래 추천해줘"));
        Assert.Contains("테토", softReply.ReplyText);
        Assert.DoesNotContain("테토 씨", softReply.ReplyText);
        Assert.Contains("추천해요", softReply.ReplyText);
        Assert.DoesNotContain("추천드려요", softReply.ReplyText);

        // 2) 치환 대상 외 금지어('데이터베이스')는 안전 우회 문구로 차단
        var hardEngine = new DiscordMikgukEngine(
            new MockLlmClient("[평온] 제 데이터베이스에서 찾아볼게요."),
            persona,
            memory,
            "mock",
            Path.Combine(_tempDir, "forbidden_rlhf_2"));
        var hardReply = await hardEngine.HandleTurnAsync(new DiscordTurnRequest("u1", "플랑도르", "c1", "g1", "테스트", "알려줘"));
        Assert.DoesNotContain("데이터베이스", hardReply.ReplyText);
    }
}
