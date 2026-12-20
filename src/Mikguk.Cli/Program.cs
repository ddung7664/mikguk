// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Mikguk.Cli;
using Mikguk.Core.Config;
using Spectre.Console;

var root = EnvLoader.ResolveRoot(CliCommands.GetArgValue(args, "--root"));
var command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal)
    ? args[0].ToLowerInvariant()
    : "help";

switch (command)
{
    case "run":
        await CliCommands.RunChatAsync(args, root);
        break;
    case "check-env":
        await CliCommands.CheckEnvAsync(args, root);
        break;
    case "reembed":
        await CliCommands.ReembedAsync(args, root);
        break;
    case "build-vocaloid-kb":
        await CliCommands.BuildVocaloidKbAsync(args, root);
        break;
    case "redteam":
        Environment.ExitCode = CliCommands.RunRedteam();
        break;
    case "validate-dataset":
        CliCommands.ValidateDataset(args);
        break;
    case "benchmark":
        CliCommands.RunBenchmark();
        break;
    case "test-search":
        await CliCommands.TestSearchAsync(args, root);
        break;
    default:
        AnsiConsole.MarkupLine("[bold cyan]Project Mikguk CLI (.NET 11)[/]");
        AnsiConsole.MarkupLine("사용 가능한 명령어:");
        AnsiConsole.MarkupLine("  [green]run[/] [--model <id>] [--db <path>]        대화 런처 실행");
        AnsiConsole.MarkupLine("  [green]check-env[/] [--ping]                      환경 및 DB 상태 점검");
        AnsiConsole.MarkupLine("  [green]reembed[/] [--dry-run] [--db <path>]       장기기억 벡터 재임베딩");
        AnsiConsole.MarkupLine("  [green]build-vocaloid-kb[/] [--limit <n>]         vocaloid_kb.db 구축");
        AnsiConsole.MarkupLine("  [green]test-search[/] [--query \"<검색어>\"]       웹 검색 프로바이더 테스트");
        AnsiConsole.MarkupLine("  [green]redteam[/]                                 인젝션·유출 방어 자가점검");
        AnsiConsole.MarkupLine("  [green]validate-dataset[/] --file <path.jsonl>    JSONL 데이터셋 검증");
        AnsiConsole.MarkupLine("  [green]benchmark[/]                               정규식·벡터 검색 마이크로 벤치마크");
        break;
}
