// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text.Json.Serialization;
using Mikguk.Core.Inference;
using Mikguk.Core.Knowledge;
using Mikguk.Core.Memory;
using Mikguk.Core.Summarization;
using Mikguk.Core.Tools;

namespace Mikguk.Core.Serialization;

/// <summary>
/// AOT 호환 System.Text.Json 소스 제너레이터 컨텍스트.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    WriteIndented = false)]
[JsonSerializable(typeof(ChatMessage))]
[JsonSerializable(typeof(ChatContentPart))]
[JsonSerializable(typeof(ChatImageUrl))]
[JsonSerializable(typeof(ChatToolDefinition))]
[JsonSerializable(typeof(ChatFunctionDefinition))]
[JsonSerializable(typeof(ChatToolCall))]
[JsonSerializable(typeof(ChatToolCallFunction))]
[JsonSerializable(typeof(ChatCompletionRequest))]
[JsonSerializable(typeof(ChatCompletionResponse))]
[JsonSerializable(typeof(ChatChoice))]
[JsonSerializable(typeof(ChatUsage))]
[JsonSerializable(typeof(EmbeddingRequest))]
[JsonSerializable(typeof(EmbeddingResponse))]
[JsonSerializable(typeof(EmbeddingItem))]
[JsonSerializable(typeof(ModelsResponse))]
[JsonSerializable(typeof(ModelItem))]
[JsonSerializable(typeof(ModelItemStatus))]
[JsonSerializable(typeof(RouterLoadRequest))]
[JsonSerializable(typeof(ActiveModelState))]
[JsonSerializable(typeof(SummaryJsonResult))]
[JsonSerializable(typeof(SummaryFactItem))]
[JsonSerializable(typeof(SummaryNicknameItem))]
[JsonSerializable(typeof(SummaryMoodAppraisal))]
[JsonSerializable(typeof(WebSearchResult))]
[JsonSerializable(typeof(WebSearchItem))]
[JsonSerializable(typeof(SearXngResponse))]
[JsonSerializable(typeof(SearXngResultItem))]
[JsonSerializable(typeof(GoogleSearchResponse))]
[JsonSerializable(typeof(GoogleSearchItem))]
[JsonSerializable(typeof(VocaDbSongsResponse))]
[JsonSerializable(typeof(VocaDbSongItem))]
[JsonSerializable(typeof(VocaDbLocalizedName))]
[JsonSerializable(typeof(VocaDbTagUsage))]
[JsonSerializable(typeof(VocaDbTag))]
[JsonSerializable(typeof(PreTurnGatewayResult))]
[JsonSerializable(typeof(PostTurnMemoryItem))]
[JsonSerializable(typeof(PostTurnGatewayResult))]
[JsonSerializable(typeof(PostTurnJobPayload))]
[JsonSerializable(typeof(List<PostTurnMemoryItem>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(Dictionary<string, object?>))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(List<ChatMessage>))]
[JsonSerializable(typeof(List<ChatContentPart>))]
[JsonSerializable(typeof(List<ChatToolCall>))]
[JsonSerializable(typeof(List<ChatToolDefinition>))]
[JsonSerializable(typeof(List<WebSearchItem>))]
public sealed partial class MikgukJsonContext : JsonSerializerContext
{
}
