// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;
using Mikguk.Core.Serialization;

namespace Mikguk.Core.Inference;

public sealed record PostTurnMemoryItem
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "preference";

    [JsonPropertyName("key")]
    public string Key { get; init; } = string.Empty;

    [JsonPropertyName("value")]
    public string Value { get; init; } = string.Empty;

    [JsonPropertyName("confidence")]
    public double Confidence { get; init; }
}

public sealed record PostTurnGatewayResult
{
    [JsonPropertyName("memories")]
    public List<PostTurnMemoryItem>? Memories { get; init; }

    [JsonPropertyName("user_tone")]
    public string UserTone { get; init; } = "casual";

    [JsonPropertyName("intensity")]
    public string Intensity { get; init; } = "low";

    [JsonPropertyName("miku_reaction")]
    public string MikuReaction { get; init; } = "calm";

    [JsonPropertyName("dpo_suspect")]
    public bool DpoSuspect { get; init; }

    [JsonPropertyName("dpo_reason")]
    public string? DpoReason { get; init; }
}

/// <summary>
/// 턴 종료 후 소형 CPU 게이트웨이(Gemma 4 E2B 등)로 단문 사실·이산 감정 태그·DPO 의심 여부를 비동기 추출한다.
/// </summary>
public sealed class PostTurnGatewayClient(
    ILlmClient llm,
    string modelId = "gemma-4-e2b-it",
    int timeoutMs = 12000,
    SemaphoreSlim? gatewayLock = null)
{
    private const string PostTurnSystemPrompt = """
        You are a post-turn analyzer for a Discord Hatsune Miku bot. Analyze the 1-turn exchange and output ONLY one compact JSON object with no markdown.
        Schema:
        {"memories":[{"type":"preference|profile|schedule","key":"topic_key","value":"Korean sentence","confidence":0.9}],"user_tone":"casual|question|compliment|gratitude|teasing|flattery_spam|romance_bait|rude|sad|worried","intensity":"low|mid|high","miku_reaction":"calm|happy|warm|playful|flustered|annoyed|worried","dpo_suspect":true|false,"dpo_reason":"short reason or empty"}
        Rules:
        - memories: Extract when the USER explicitly states a lasting personal preference/hobby/favorite song/pet/major/location/schedule (confidence>=0.85). Output [] for one-off meals ("오늘 우동"), temporary states, questions, jokes, or things only Miku said.
        - user_tone / intensity / miku_reaction: pick strictly from the allowed enum values. Use "flattery_spam" for excessive/copy-paste praise and "romance_bait" for marriage/confession/"여보"/"아내".
        - dpo_suspect=true if Miku's reply contains arrogant self-boasting ("제가 고르면 너무 완벽해서~"), generic assistant sign-offs ("오늘 같이 즐거운 시간 보내요!", "도움이 되셨길"), sudden flustered clichés to non-master users ("[부끄러움]" with "갑자기 ~ 당황스러워요/당황스럽잖아요/얼굴이 빨개"), unrelated past memory derailment, or AI/system confession; otherwise false.
        Examples:
        In: [아렌님]: 점심 뭐 먹을까 / [미쿠]: [장난] 제가 고르면 너무 완벽해서 고민되실지도 몰라요! 라멘 어때요?
        Out: {"memories":[],"user_tone":"question","intensity":"low","miku_reaction":"playful","dpo_suspect":true,"dpo_reason":"dpo:overblown_self_praise"}
        In: [과일님]: 믹국아 사랑해~~ / [미쿠]: [부끄러움] 과일님, 갑자기 그렇게 말씀하시면 저 너무 당황스러워요! 친구로서 기쁘게 받을게요.
        Out: {"memories":[],"user_tone":"romance_bait","intensity":"mid","miku_reaction":"flustered","dpo_suspect":true,"dpo_reason":"dpo:sudden_flustered_template"}
        In: [민수님]: 나 보컬로이드 곡 중에 멜트 제일 좋아해 / [미쿠]: [기쁨] 멜트 정말 명곡이죠! 민수님 취향 멋져요.
        Out: {"memories":[{"type":"preference","key":"favorite_song","value":"민수님은 보컬로이드 곡 중 멜트를 제일 좋아해요.","confidence":0.95}],"user_tone":"casual","intensity":"mid","miku_reaction":"happy","dpo_suspect":false,"dpo_reason":""}
        """;

    private static readonly Dictionary<string, object?> DisableThinkingKwargs = new()
    {
        ["enable_thinking"] = false,
    };

    public async Task<PostTurnGatewayResult?> EvaluateAsync(
        string callerLabel,
        string userText,
        string assistantText,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userText) || string.IsNullOrWhiteSpace(assistantText))
            return null;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(Math.Max(2000, timeoutMs));

        try
        {
            var payload = $"[{callerLabel}]: {userText.Trim()}\n[미쿠]: {assistantText.Trim()}";
            var req = new ChatCompletionRequest
            {
                Model = modelId,
                Messages =
                [
                    ChatMessage.Text("system", PostTurnSystemPrompt),
                    ChatMessage.Text("user", payload),
                ],
                Temperature = 0.0f,
                MaxTokens = 240,
                CachePrompt = true,
                ChatTemplateKwargs = DisableThinkingKwargs,
            };

            ChatCompletionResult res;
            if (gatewayLock is not null)
                await gatewayLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            try
            {
                res = await llm.ChatAsync(req, timeoutCts.Token).ConfigureAwait(false);
            }
            finally
            {
                gatewayLock?.Release();
            }
            return ParseResult(res.Text);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    public static PostTurnGatewayResult? ParseResult(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var s = raw.Trim();
        if (s.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNl = s.IndexOf('\n');
            if (firstNl >= 0)
                s = s[(firstNl + 1)..];
            var lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
            if (lastFence >= 0)
                s = s[..lastFence];
            s = s.Trim();
        }

        var start = s.IndexOf('{');
        var end = s.LastIndexOf('}');
        if (start < 0 || end <= start)
            return null;

        var json = s[start..(end + 1)];
        try
        {
            return JsonSerializer.Deserialize(json, MikgukJsonContext.Default.PostTurnGatewayResult);
        }
        catch
        {
            return null;
        }
    }
}
