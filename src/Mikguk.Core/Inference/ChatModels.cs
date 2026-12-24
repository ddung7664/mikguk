// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mikguk.Core.Inference;

/// <summary>
/// 멀티모달(text / image_url) 확장 가능한 채팅 콘텐츠 파트 DTO.
/// </summary>
public sealed record ChatContentPart
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "text";

    [JsonPropertyName("text")]
    public string? Text { get; init; }

    [JsonPropertyName("image_url")]
    public ChatImageUrl? ImageUrl { get; init; }

    public static ChatContentPart FromText(string text) => new() { Type = "text", Text = text };

    public static ChatContentPart FromImageUrl(string url, string? detail = null) =>
        new() { Type = "image_url", ImageUrl = new ChatImageUrl { Url = url, Detail = detail } };
}

public sealed record ChatImageUrl
{
    [JsonPropertyName("url")]
    public string Url { get; init; } = string.Empty;

    [JsonPropertyName("detail")]
    public string? Detail { get; init; }
}

public sealed record ChatMessage
{
    [JsonPropertyName("role")]
    public string Role { get; init; } = "user";

    /// <summary>
    /// 문자열 또는 ChatContentPart[] 배열 모두 직렬화 가능.
    /// </summary>
    [JsonPropertyName("content")]
    public JsonElement? Content { get; init; }

    [JsonPropertyName("tool_calls")]
    public List<ChatToolCall>? ToolCalls { get; init; }

    [JsonPropertyName("tool_call_id")]
    public string? ToolCallId { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    public static ChatMessage Text(string role, string content) => new()
    {
        Role = role,
        Content = JsonSerializer.SerializeToElement(content, Serialization.MikgukJsonContext.Default.String),
    };

    public static ChatMessage Parts(string role, IReadOnlyList<ChatContentPart> parts) => new()
    {
        Role = role,
        Content = JsonSerializer.SerializeToElement(parts.ToList(), Serialization.MikgukJsonContext.Default.ListChatContentPart),
    };

    public static ChatMessage ToolResult(string toolCallId, string name, string jsonContent) => new()
    {
        Role = "tool",
        ToolCallId = toolCallId,
        Name = name,
        Content = JsonSerializer.SerializeToElement(jsonContent, Serialization.MikgukJsonContext.Default.String),
    };

    public string GetTextContent()
    {
        if (Content is not { } elem)
            return string.Empty;

        if (elem.ValueKind == JsonValueKind.String)
            return elem.GetString() ?? string.Empty;

        if (elem.ValueKind == JsonValueKind.Array)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var part in elem.EnumerateArray())
            {
                if (part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(t.GetString());
                }
            }
            return sb.ToString();
        }

        return elem.GetRawText();
    }
}

public sealed record ChatToolDefinition
{
    [JsonPropertyName("type")]
    public string Type { get; init; } = "function";

    [JsonPropertyName("function")]
    public ChatFunctionDefinition Function { get; init; } = new();
}

public sealed record ChatFunctionDefinition
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; init; } = string.Empty;

    [JsonPropertyName("parameters")]
    public JsonElement? Parameters { get; init; }
}

public sealed record ChatToolCall
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = "function";

    [JsonPropertyName("function")]
    public ChatToolCallFunction Function { get; init; } = new();
}

public sealed record ChatToolCallFunction
{
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [JsonPropertyName("arguments")]
    public string Arguments { get; init; } = "{}";
}

public sealed record ChatCompletionRequest
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;

    [JsonPropertyName("messages")]
    public List<ChatMessage> Messages { get; init; } = [];

    [JsonPropertyName("temperature")]
    public float? Temperature { get; init; }

    [JsonPropertyName("max_tokens")]
    public int? MaxTokens { get; init; }

    [JsonPropertyName("top_p")]
    public float? TopP { get; init; }

    [JsonPropertyName("reasoning_effort")]
    public string? ReasoningEffort { get; init; }

    [JsonPropertyName("tools")]
    public List<ChatToolDefinition>? Tools { get; init; }

    [JsonPropertyName("stream")]
    public bool? Stream { get; init; }

    [JsonPropertyName("cache_prompt")]
    public bool? CachePrompt { get; init; }

    [JsonPropertyName("chat_template_kwargs")]
    public Dictionary<string, object?>? ChatTemplateKwargs { get; init; }
}

public sealed record ChatCompletionResponse
{
    [JsonPropertyName("id")]
    public string? Id { get; init; }

    [JsonPropertyName("model")]
    public string? Model { get; init; }

    [JsonPropertyName("choices")]
    public List<ChatChoice> Choices { get; init; } = [];

    [JsonPropertyName("usage")]
    public ChatUsage? Usage { get; init; }

    public ChatMessage? FirstMessage => Choices.Count > 0 ? Choices[0].Message : null;
    public string FirstText => FirstMessage?.GetTextContent() ?? string.Empty;
}

public sealed record ChatChoice
{
    [JsonPropertyName("index")]
    public int Index { get; init; }

    [JsonPropertyName("message")]
    public ChatMessage? Message { get; init; }

    [JsonPropertyName("finish_reason")]
    public string? FinishReason { get; init; }
}

public sealed record ChatUsage
{
    [JsonPropertyName("prompt_tokens")]
    public int PromptTokens { get; init; }

    [JsonPropertyName("completion_tokens")]
    public int CompletionTokens { get; init; }

    [JsonPropertyName("total_tokens")]
    public int TotalTokens { get; init; }
}

public sealed record ModelsResponse
{
    [JsonPropertyName("data")]
    public List<ModelItem> Data { get; init; } = [];
}

public sealed record ModelItem
{
    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("owned_by")]
    public string? OwnedBy { get; init; }

    [JsonPropertyName("status")]
    public ModelItemStatus? Status { get; init; }
}

public sealed record ModelItemStatus
{
    [JsonPropertyName("value")]
    public string? Value { get; init; }

    [JsonPropertyName("failed")]
    public bool? Failed { get; init; }
}

public sealed record RouterLoadRequest
{
    [JsonPropertyName("model")]
    public string Model { get; init; } = string.Empty;
}

public sealed record ActiveModelState
{
    [JsonPropertyName("model_id")]
    public string ActiveModel { get; init; } = string.Empty;

    [JsonPropertyName("updated_at")]
    public string? UpdatedAt { get; init; }
}
