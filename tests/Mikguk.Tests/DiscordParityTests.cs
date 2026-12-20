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
        handler.States["sample-light-4b"] = "loaded";
        handler.States["sample-chat-12b"] = "unloaded";
        handler.States["kure-v1"] = "unloaded";

        using var http = new HttpClient(handler);
        using var ctrl = new LlamaRouterController(
            baseUrl: "http://localhost:1234/v1",
            apiKey: "lm-studio",
            stateFilePath: Path.Combine(_tempDir, "active_model_embed.json"),
            embedModelId: "kure-v1",
            httpClient: http);

        var loadRes = await ctrl.LoadModelWithEmbedAsync("sample-chat-12b");
        Assert.Equal("sample-chat-12b", loadRes.Model);
        Assert.False(loadRes.AlreadyLoaded);
        Assert.True(loadRes.EmbedLoaded);
        Assert.Equal(["sample-light-4b"], loadRes.Unloaded);
        Assert.Equal("loaded", handler.States["sample-chat-12b"]);
        Assert.Equal("loaded", handler.States["kure-v1"]);
        Assert.Equal("unloaded", handler.States["sample-light-4b"]);

        var status = await ctrl.FormatStatusAsync();
        Assert.Contains("`sample-chat-12b` (채팅): `loaded`", status);
        Assert.Contains("`kure-v1` (임베딩): `loaded`", status);

        var unloadedChatOnly = await ctrl.UnloadChatModelsAsync(includeEmbed: false);
        Assert.Equal(["sample-chat-12b"], unloadedChatOnly);
        Assert.Equal("loaded", handler.States["kure-v1"]);

        handler.States["sample-chat-12b"] = "loaded";
        var unloadedAll = await ctrl.UnloadChatModelsAsync(includeEmbed: true);
        Assert.Contains("sample-chat-12b", unloadedAll);
        Assert.Contains("kure-v1", unloadedAll);
        Assert.Equal("unloaded", handler.States["sample-chat-12b"]);
        Assert.Equal("unloaded", handler.States["kure-v1"]);
    }

    [Fact]
    public async Task LlamaRouterController_SwitchModel_PollsAndRollsBackOnFailure()
    {
        var statePath = Path.Combine(_tempDir, "active_model_switch.json");
        var handler = new FakeRouterHandler();
        handler.States["sample-light-4b"] = "loaded";
        handler.States["sample-chat-12b"] = "unloaded";
        handler.States["kure-v1"] = "unloaded";
        handler.LoadingPollsRemaining["sample-chat-12b"] = 2;

        using var http = new HttpClient(handler);
        using var ctrl = new LlamaRouterController(
            baseUrl: "http://localhost:1234/v1",
            apiKey: "",
            stateFilePath: statePath,
            embedModelId: "kure-v1",
            httpClient: http);

        var missingRes = await ctrl.SwitchModelAsync(
            "non-existent-model",
            currentModel: "sample-light-4b",
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.False(missingRes.Success);
        Assert.Contains("등록되어 있지 않아요", missingRes.Message);

        var okRes = await ctrl.SwitchModelAsync(
            "sample-chat-12b",
            currentModel: "sample-light-4b",
            waitTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.True(okRes.Success);
        Assert.Equal("sample-chat-12b", okRes.ActiveModel);
        Assert.True(okRes.EmbedLoaded);
        Assert.Equal(["sample-light-4b"], okRes.PreviousModels);
        Assert.Equal("sample-chat-12b", ctrl.ReadActiveModelState());

        // 다음 전환에서 대상 모델 로드 실패 → 직전 모델(sample-chat-12b)로 롤백되어야 함
        handler.FailLoadModels.Add("sample-light-4b");
        var failRes = await ctrl.SwitchModelAsync(
            "sample-light-4b",
            currentModel: "sample-chat-12b",
            waitTimeout: TimeSpan.FromSeconds(5),
            pollInterval: TimeSpan.FromMilliseconds(10));
        Assert.False(failRes.Success);
        Assert.Equal("sample-chat-12b", failRes.RolledBackModel);
        Assert.Equal("loaded", handler.States["sample-chat-12b"]);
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

        await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "마스터유저", "c1", "g1", "테스트", "저녁 뭐 먹을까?", IsMaster: true));
        engine.RecordPassiveMessage("c1", "g1", "민수", "얘가 맥락 읽을 수 있을까?", userId: "u2", isMaster: false);
        await engine.HandleTurnAsync(new DiscordTurnRequest("u2", "민수", "c1", "g1", "테스트", "미쿠야 저번에 추천했던걸로 돌려막지마", IsMaster: false));

        var msgs = mock.LastRequest!.Messages;
        Assert.Contains(msgs, m => m.Role == "user" && m.GetTextContent() == "[마스터]: 저녁 뭐 먹을까?");
        Assert.Contains(msgs, m => m.Role == "assistant" && m.GetTextContent().Contains("볶음밥 어때요?"));
        Assert.Contains(msgs, m => m.Role == "user" && m.GetTextContent() == "[민수님]: 얘가 맥락 읽을 수 있을까?");
        Assert.Contains("[민수님]: 미쿠야 저번에 추천했던걸로 돌려막지마", msgs[^1].GetTextContent());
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
            EpisodicSummary = "민수님이 기타 이야기를 하셨어요.",
            EmotionTag = "기쁨",
            ImportanceScore = 0.6,
            Facts =
            [
                new SummaryFactItem { Key = "profile:bad1", Category = "profile", Value = "마스터는 부산에 살아요." },
                new SummaryFactItem { Key = "profile:bad2", Category = "profile", Value = "철수님은 야구를 좋아해요." },
                new SummaryFactItem { Key = "user_preference:music", Category = "user_preference", Value = "민수님은 기타 연주를 좋아해요." },
            ],
        };

        var res = await SessionSummarizer.StoreSummaryAsync(
            repo, "s1", parsed, "기타 연주 좋아해", injectionDetected: false, nextIdx: 2,
            callerLabel: "민수님", isGuildChannel: true);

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
            "u2", "민수", "c1", "g1", "테스트", "오늘 날씨 검색해줘", IsMaster: false));

        Assert.Contains("민수님", reply.ReplyText);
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

        var reply = await engine.HandleTurnAsync(new DiscordTurnRequest("u1", "마스터유저", "c1", "g1", "테스트", "안녕", IsMaster: true));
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
}
