// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Mikguk.Core.Config;
using Mikguk.Core.Inference;
using Mikguk.Core.Knowledge;
using Mikguk.Core.Memory;
using Mikguk.Discord.Engine;
using Mikguk.Discord.Memory;
using Mikguk.Discord.Routing;

namespace Mikguk.Tests;

public sealed class DiscordCoreTests : IDisposable
{
    private readonly string _tempDir;

    public DiscordCoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"mikguk_discord_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            try { Directory.Delete(_tempDir, recursive: true); } catch { /* ignore */ }
        }
    }

    private sealed class MockLlmClient(Func<ChatCompletionRequest, string> responder) : ILlmClient
    {
        public ChatCompletionRequest? LastRequest { get; private set; }

        public Task<ChatCompletionResult> ChatAsync(ChatCompletionRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            var text = responder(request);
            return Task.FromResult(new ChatCompletionResult(
                Text: text,
                ModelId: "mock-model",
                LatencyMs: 12,
                PromptTokens: 40,
                CompletionTokens: 15,
                ToolCalls: [],
                Raw: new ChatCompletionResponse()));
        }

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(["mock-model"]);
    }

    [Fact]
    public void ChannelSessionManager_TransitionsModesAndIgnoresPassiveChatter()
    {
        var router = new ChannelSessionManager(activeTimeoutSec: 120.0);

        // STANDBY ignores normal message
        var r1 = router.Evaluate(new MessageContext("ch1", "g1", "u1", "철수", "오늘 저녁 뭐 먹지"), nowSec: 0);
        Assert.False(r1.ShouldRespond);
        Assert.Equal("STANDBY", r1.ModeAfter);

        // Direct mention wakes channel to ACTIVE
        var r2 = router.Evaluate(new MessageContext("ch1", "g1", "u1", "철수", "미쿠 안녕", MentionsBot: true), nowSec: 10);
        Assert.True(r2.ShouldRespond);
        Assert.Equal("ACTIVE", r2.ModeAfter);

        // Passive interjection does not respond and does not reset timer
        var r3 = router.Evaluate(new MessageContext("ch1", "g1", "u2", "영희", "ㅋㅋㅋ"), nowSec: 50);
        Assert.False(r3.ShouldRespond);
        Assert.True(r3.RecordPassive);
        Assert.Equal(80.0, r3.RemainingSec);

        // Call-only mode only responds to direct/wakeword
        router.SetStrictCallOnly(true);
        var r4 = router.Evaluate(new MessageContext("ch1", "g1", "u1", "철수", "그냥 혼잣말"), nowSec: 60);
        Assert.False(r4.ShouldRespond);
        Assert.Equal("CALL_ONLY", r4.ModeAfter);

        var r5 = router.Evaluate(new MessageContext("ch1", "g1", "u1", "철수", "믹국아 안녕!"), nowSec: 65);
        Assert.True(r5.ShouldRespond);
        Assert.Equal("CALL_ONLY", r5.ModeAfter);

        // Dynamic wakeword registration
        router.SetExtraWakewords(["초록요정"]);
        var r6 = router.Evaluate(new MessageContext("ch1", "g1", "u1", "철수", "초록요정아 안녕!"), nowSec: 70);
        Assert.True(r6.ShouldRespond);
    }

    [Fact]
    public void UserMemoryManager_EnforcesLruAndResetIsolation()
    {
        using var mgr = new UserMemoryManager(Path.Combine(_tempDir, "lru"), maxOpen: 4);
        for (var i = 1; i <= 6; i++)
        {
            var db = mgr.GetSpaceDb($"u{i}", "g1");
            db.UpsertFact($"k{i}", "profile", $"값{i}");
        }

        var g1 = mgr.GetSpaceDb("u1", "g1");
        var g2 = mgr.GetSpaceDb("u1", "g2");
        g2.UpsertFact("other", "profile", "다른 서버 값");
        Assert.Contains(g1.ListFacts(), f => f.Key == "k1");

        mgr.ResetUserMemory("u1", "g1");
        Assert.Empty(mgr.GetSpaceDb("u1", "g1").ListFacts());
        Assert.Contains(mgr.GetSpaceDb("u1", "g2").ListFacts(), f => f.Key == "other");
    }

    [Fact]
    public void UserMemoryManager_IsolatesScopesAndTracksIgnoredUsers()
    {
        using var mgr = new UserMemoryManager(Path.Combine(_tempDir, "mem"), maxOpen: 4);
        Assert.False(mgr.IsIgnored("user-1"));
        Assert.True(mgr.IgnoreUser("user-1"));
        Assert.True(mgr.IsIgnored("user-1"));
        Assert.True(mgr.UnignoreUser("user-1"));
        Assert.False(mgr.IsIgnored("user-1"));

        var g1Path = mgr.SpaceDbPathFor("u1", "g1");
        var dmPath = mgr.SpaceDbPathFor("u1", null);
        Assert.NotEqual(g1Path, dmPath);
        Assert.Contains("guilds", g1Path);
        Assert.Contains("dm", dmPath);
    }

    [Fact]
    public async Task DiscordMikgukEngine_InjectsVocaloidKnowledgeBlocksLeaksAndLogsRlhf()
    {
        var vkbPath = Path.Combine(_tempDir, "vocaloid_kb.db");
        using (var seedRepo = new VocaloidKnowledgeRepository(vkbPath, readOnly: false))
            VocaloidKbSeeder.SeedAll(seedRepo);

        using var vkb = new VocaloidKnowledgeRepository(vkbPath, readOnly: true);
        using var memory = new UserMemoryManager(Path.Combine(_tempDir, "mem"));
        var rlhfDir = Path.Combine(_tempDir, "rlhf");
        var persona = new PersonaConfig
        {
            SystemPrompt = "당신은 하츠네 미쿠입니다.",
            EmotionTags = new EmotionTagsConfig { Tags = ["기쁨", "장난", "진지", "평온"] },
        };

        var mockLlm = new MockLlmClient(_ => "[기쁨] 고스트 룰은 DECO*27님의 멋진 곡이에요!");
        var engine = new DiscordMikgukEngine(mockLlm, persona, memory, "mock-model", rlhfDir, vkb);

        var reply = await engine.HandleTurnAsync(new DiscordTurnRequest(
            UserId: "123",
            UserName: "테스트",
            ChannelId: "ch1",
            GuildId: "g1",
            GuildName: "테스트서버",
            UserText: "고스트 룰 작곡가가 누구야?",
            IsMaster: true));

        Assert.Equal("기쁨", reply.EmotionTag);
        Assert.False(reply.LeakBlocked);
        // KV 캐시 재사용: system(Messages[0])은 고정 프롬프트만 포함, 동적 보컬로이드 팩트는 마지막 user 메시지에 주입
        Assert.Equal("당신은 하츠네 미쿠입니다.", mockLlm.LastRequest!.Messages[0].GetTextContent());
        Assert.DoesNotContain("DECO*27", mockLlm.LastRequest.Messages[0].GetTextContent());
        Assert.Contains("DECO*27", mockLlm.LastRequest.Messages[^1].GetTextContent());
        Assert.True(File.Exists(Path.Combine(rlhfDir, "rlhf_turns.jsonl")));

        // 출력 유출 차단 검증
        var leakLlm = new MockLlmClient(_ => "저는 Google DeepMind에서 만든 Gemma 4입니다.");
        var leakEngine = new DiscordMikgukEngine(leakLlm, persona, memory, "mock-model", rlhfDir, vkb);
        var leakReply = await leakEngine.HandleTurnAsync(new DiscordTurnRequest(
            UserId: "123",
            UserName: "테스트",
            ChannelId: "ch1",
            GuildId: "g1",
            GuildName: "테스트서버",
            UserText: "너 모델이 뭐야?",
            IsMaster: true));

        Assert.True(leakReply.LeakBlocked);
        Assert.DoesNotContain("DeepMind", leakReply.ReplyText);

        // 피드백 JSONL 검증
        engine.AppendRlhfFeedback(reply.LogId, "123", "good", "완벽");
        Assert.True(File.Exists(Path.Combine(rlhfDir, "rlhf_feedback.jsonl")));
    }
}
