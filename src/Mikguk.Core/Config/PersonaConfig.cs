// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using YamlDotNet.RepresentationModel;

namespace Mikguk.Core.Config;

public sealed class PersonaConfig
{
    public MasterInfo? Master { get; set; }
    public CharacterInfo Character { get; set; } = new();
    public string UserTitle { get; set; } = "마스터";
    public string FirstPerson { get; set; } = "저";
    public string SpeechStyle { get; set; } = "해요체";
    public EmotionTagsConfig EmotionTags { get; set; } = new();
    public List<string> ForbiddenPhrases { get; set; } = [];
    public bool ThinkingMode { get; set; }
    public string SystemPrompt { get; set; } = string.Empty;

    public static PersonaConfig Load(string path)
    {
        var yaml = File.ReadAllText(path);
        var stream = new YamlStream();
        using var reader = new StringReader(yaml);
        stream.Load(reader);

        var config = new PersonaConfig();
        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return config;

        if (YamlNodeHelpers.GetMapping(root, "master") is { } masterNode)
        {
            config.Master = new MasterInfo
            {
                DiscordId = YamlNodeHelpers.GetString(masterNode, "discord_id"),
                Username = YamlNodeHelpers.GetString(masterNode, "username"),
                Title = YamlNodeHelpers.GetString(masterNode, "title", "마스터"),
            };
        }

        if (YamlNodeHelpers.GetMapping(root, "character") is { } charNode)
        {
            config.Character = new CharacterInfo
            {
                Name = YamlNodeHelpers.GetString(charNode, "name", "하츠네 미쿠"),
                EnglishName = YamlNodeHelpers.GetString(charNode, "english_name", "Hatsune Miku"),
                Age = YamlNodeHelpers.GetInt(charNode, "age", 16),
                Birthday = YamlNodeHelpers.GetString(charNode, "birthday", "8월 31일"),
                DebutDate = YamlNodeHelpers.GetString(charNode, "debut_date", "2007-08-31"),
                HeightCm = YamlNodeHelpers.GetInt(charNode, "height_cm", 158),
                WeightKg = YamlNodeHelpers.GetInt(charNode, "weight_kg", 42),
                CvNumber = YamlNodeHelpers.GetString(charNode, "cv_number", "01"),
                Developer = YamlNodeHelpers.GetString(charNode, "developer", "크립톤 퓨처 미디어"),
                VoiceProvider = YamlNodeHelpers.GetString(charNode, "voice_provider", "후지타 사키"),
                ImageColor = YamlNodeHelpers.GetString(charNode, "image_color", "#39C5BB"),
                Tagline = YamlNodeHelpers.GetString(charNode, "tagline", "미래에서 온 첫 번째 소리"),
                Aliases = YamlNodeHelpers.GetStringList(charNode, "aliases"),
            };
        }

        config.UserTitle = YamlNodeHelpers.GetString(root, "user_title", config.Master?.Title ?? "마스터");
        config.FirstPerson = YamlNodeHelpers.GetString(root, "first_person", "저");
        config.SpeechStyle = YamlNodeHelpers.GetString(root, "speech_style", "해요체");
        config.ForbiddenPhrases = YamlNodeHelpers.GetStringList(root, "forbidden_phrases");
        config.ThinkingMode = YamlNodeHelpers.GetBool(root, "thinking_mode", false);
        config.SystemPrompt = YamlNodeHelpers.GetString(root, "system_prompt");

        if (YamlNodeHelpers.GetMapping(root, "emotion_tags") is { } emotionNode)
        {
            config.EmotionTags = new EmotionTagsConfig
            {
                Enabled = YamlNodeHelpers.GetBool(emotionNode, "enabled", true),
                HideInChatUi = YamlNodeHelpers.GetBool(emotionNode, "hide_in_chat_ui", true),
                Format = YamlNodeHelpers.GetString(emotionNode, "format", "[태그] 대사"),
                Tags = YamlNodeHelpers.GetStringList(emotionNode, "tags"),
            };
        }

        return config;
    }

    public static PersonaConfig LoadFromRoot(string rootPath, bool preferDiscord = false)
    {
        var candidates = preferDiscord
            ? new[]
            {
                Path.Combine(rootPath, "discord-bot", "config", "persona_discord.yaml"),
                Path.Combine(rootPath, "config", "persona_discord.yaml"),
                Path.Combine(rootPath, "config", "persona.yaml"),
            }
            : new[]
            {
                Path.Combine(rootPath, "config", "persona.yaml"),
                Path.Combine(rootPath, "discord-bot", "config", "persona_discord.yaml"),
                Path.Combine(rootPath, "config", "persona_discord.yaml"),
            };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return Load(path);
        }

        return new PersonaConfig();
    }
}

public sealed class MasterInfo
{
    public string DiscordId { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Title { get; set; } = "마스터";
}

public sealed class CharacterInfo
{
    public string Name { get; set; } = "하츠네 미쿠";
    public string EnglishName { get; set; } = "Hatsune Miku";
    public int Age { get; set; } = 16;
    public string Birthday { get; set; } = "8월 31일";
    public string DebutDate { get; set; } = "2007-08-31";
    public int HeightCm { get; set; } = 158;
    public int WeightKg { get; set; } = 42;
    public string CvNumber { get; set; } = "01";
    public string Developer { get; set; } = "크립톤 퓨처 미디어";
    public string VoiceProvider { get; set; } = "후지타 사키";
    public string ImageColor { get; set; } = "#39C5BB";
    public string Tagline { get; set; } = "미래에서 온 첫 번째 소리";
    public List<string> Aliases { get; set; } = [];
}

public sealed class EmotionTagsConfig
{
    public bool Enabled { get; set; } = true;
    public bool HideInChatUi { get; set; } = true;
    public string Format { get; set; } = "[태그] 대사";
    public List<string> Tags { get; set; } = [];
}
