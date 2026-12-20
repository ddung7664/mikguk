// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Mikguk.Core.Memory;

/// <summary>
/// `if (isDiscord)` 분기를 대체하는 대화 맥락 주입 레코드.
/// </summary>
public sealed record ConversationContext(
    string SessionId,
    string CallerLabel = "마스터",
    bool IsMaster = true,
    bool IsGuildChannel = false,
    bool IsGuildOwner = false,
    bool CoarseTime = false,
    bool IncludeMoodAndNicknames = true,
    string? SpaceId = null,
    string? SpaceName = null,
    string? UserId = null);

/// <summary>
/// 장기기억 스코프 옵션 레코드.
/// </summary>
public sealed record MemoryScope(
    string DbPath,
    string? ProfileDbPath = null,
    string? SelfDbPath = null,
    string? GuildSharedDbPath = null,
    string? SharedCacheDbPath = null);
