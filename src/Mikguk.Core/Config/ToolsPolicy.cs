// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using YamlDotNet.RepresentationModel;

namespace Mikguk.Core.Config;

/// <summary>
/// 리플렉션 없는 AOT 안전 YamlDotNet.RepresentationModel 헬퍼.
/// </summary>
internal static class YamlNodeHelpers
{
    public static YamlMappingNode? GetMapping(YamlMappingNode parent, string key) =>
        parent.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node as YamlMappingNode : null;

    public static string GetString(YamlMappingNode parent, string key, string defaultValue = "") =>
        parent.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode scalar && scalar.Value is not null
            ? scalar.Value
            : defaultValue;

    public static int GetInt(YamlMappingNode parent, string key, int defaultValue = 0) =>
        int.TryParse(GetString(parent, key), out var val) ? val : defaultValue;

    public static bool GetBool(YamlMappingNode parent, string key, bool defaultValue = false)
    {
        var raw = GetString(parent, key);
        if (bool.TryParse(raw, out var val))
            return val;
        return defaultValue;
    }

    public static List<string> GetStringList(YamlMappingNode parent, string key)
    {
        var result = new List<string>();
        if (parent.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlSequenceNode seq)
        {
            foreach (var child in seq.Children)
            {
                if (child is YamlScalarNode scalar && !string.IsNullOrEmpty(scalar.Value))
                    result.Add(scalar.Value);
            }
        }
        return result;
    }
}

public sealed class ToolsPolicy
{
    public PolicyHeader? Policy { get; set; }
    public Dictionary<string, ToolPolicyEntry> AutoExecute { get; set; } = new(StringComparer.Ordinal);
    public Dictionary<string, ToolPolicyEntry> RequireApproval { get; set; } = new(StringComparer.Ordinal);

    public bool RequiresApproval(string toolName) =>
        RequireApproval.ContainsKey(toolName);

    public bool IsEnabled(string toolName) =>
        AutoExecute.TryGetValue(toolName, out var entry) && entry.Enabled;

    public static ToolsPolicy Load(string path)
    {
        var policy = new ToolsPolicy();
        if (!File.Exists(path))
            return policy;

        var yaml = File.ReadAllText(path);
        var stream = new YamlStream();
        using var reader = new StringReader(yaml);
        stream.Load(reader);

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
            return policy;

        if (YamlNodeHelpers.GetMapping(root, "policy") is { } headerNode)
        {
            policy.Policy = new PolicyHeader
            {
                Description = YamlNodeHelpers.GetString(headerNode, "description"),
                DefaultMode = YamlNodeHelpers.GetString(headerNode, "default_mode", "companion"),
            };
        }

        LoadEntries(root, "auto_execute", policy.AutoExecute);
        LoadEntries(root, "require_approval", policy.RequireApproval);
        return policy;
    }

    private static void LoadEntries(YamlMappingNode root, string sectionKey, Dictionary<string, ToolPolicyEntry> target)
    {
        var section = YamlNodeHelpers.GetMapping(root, sectionKey);
        if (section is null)
            return;

        foreach (var (k, v) in section.Children)
        {
            if (k is not YamlScalarNode keyNode || string.IsNullOrEmpty(keyNode.Value) || v is not YamlMappingNode entryNode)
                continue;

            target[keyNode.Value] = new ToolPolicyEntry
            {
                Description = YamlNodeHelpers.GetString(entryNode, "description"),
                Enabled = YamlNodeHelpers.GetBool(entryNode, "enabled", true),
                ProactiveOnUnknown = YamlNodeHelpers.GetBool(entryNode, "proactive_on_unknown", false),
                ApprovalRequired = YamlNodeHelpers.GetBool(entryNode, "approval_required", false),
                AllowedApps = YamlNodeHelpers.GetStringList(entryNode, "allowed_apps"),
            };
        }
    }

    public static ToolsPolicy LoadFromRoot(string rootPath, bool preferDiscord = false)
    {
        var candidates = preferDiscord
            ? new[]
            {
                Path.Combine(rootPath, "discord-bot", "config", "tools_discord.yaml"),
                Path.Combine(rootPath, "config", "tools_discord.yaml"),
                Path.Combine(rootPath, "config", "tools.yaml"),
            }
            : new[]
            {
                Path.Combine(rootPath, "config", "tools.yaml"),
                Path.Combine(rootPath, "discord-bot", "config", "tools_discord.yaml"),
                Path.Combine(rootPath, "config", "tools_discord.yaml"),
            };

        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return Load(path);
        }

        return new ToolsPolicy();
    }
}

public sealed class PolicyHeader
{
    public string Description { get; set; } = string.Empty;
    public string DefaultMode { get; set; } = "companion";
}

public sealed class ToolPolicyEntry
{
    public string Description { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public bool ProactiveOnUnknown { get; set; }
    public bool ApprovalRequired { get; set; }
    public List<string> AllowedApps { get; set; } = [];
}
