// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Mikguk.Core.Config;

/// <summary>
/// .env / .env.example 로더 및 MIKGUK_ROOT 경로 해석기.
/// </summary>
public static class EnvLoader
{
    public static string ResolveRoot(string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
            return Path.GetFullPath(explicitRoot);

        var envRoot = Environment.GetEnvironmentVariable("MIKGUK_ROOT");
        if (!string.IsNullOrWhiteSpace(envRoot))
            return Path.GetFullPath(envRoot);

        // 현재 작업 디렉터리부터 상위로 탐색해 config/ 또는 dotnet/가 있는 저장소 루트를 찾는다.
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "config")) &&
                Directory.Exists(Path.Combine(dir.FullName, "memory")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    public static Dictionary<string, string> Load(string rootPath, bool setEnvironmentVariables = false)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var examplePath = Path.Combine(rootPath, ".env.example");
        var envPath = Path.Combine(rootPath, ".env");

        if (File.Exists(examplePath))
            ParseFileInto(examplePath, values);
        if (File.Exists(envPath))
            ParseFileInto(envPath, values);

        if (setEnvironmentVariables)
        {
            foreach (var kv in values)
            {
                if (Environment.GetEnvironmentVariable(kv.Key) is null)
                    Environment.SetEnvironmentVariable(kv.Key, kv.Value);
            }
        }

        return values;
    }

    public static string Get(
        IReadOnlyDictionary<string, string> env,
        string key,
        string defaultValue = "")
    {
        var proc = Environment.GetEnvironmentVariable(key);
        if (!string.IsNullOrEmpty(proc))
            return proc;
        return env.TryGetValue(key, out var val) && !string.IsNullOrEmpty(val)
            ? val
            : defaultValue;
    }

    private static void ParseFileInto(string filePath, Dictionary<string, string> target)
    {
        foreach (var rawLine in File.ReadLines(filePath))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
                continue;

            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (value.Length >= 2 &&
                ((value[0] == '"' && value[^1] == '"') ||
                 (value[0] == '\'' && value[^1] == '\'')))
            {
                value = value[1..^1];
            }

            target[key] = value;
        }
    }
}
