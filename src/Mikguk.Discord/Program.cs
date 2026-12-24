// Copyright (c) 2026 ArenStudio
// SPDX-License-Identifier: AGPL-3.0-or-later

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mikguk.Core.Config;
using Mikguk.Core.Inference;
using Mikguk.Core.Memory;
using Mikguk.Core.Tools;
using Mikguk.Discord.Bot;
using Mikguk.Discord.Engine;
using Mikguk.Discord.Memory;
using Mikguk.Discord.Routing;
using Mikguk.Discord.Workers;
using NetCord.Gateway;
using NetCord.Hosting.Gateway;
using NetCord.Hosting.Services;
using NetCord.Hosting.Services.ApplicationCommands;

var root = EnvLoader.ResolveRoot(GetArgValue(args, "--root"));
var env = EnvLoader.Load(root);

var token = EnvLoader.Get(env, "DISCORD_BOT_TOKEN");
if (string.IsNullOrWhiteSpace(token))
{
    Console.Error.WriteLine("[오류] DISCORD_BOT_TOKEN이 .env 또는 환경변수에 설정되어 있지 않습니다.");
    return;
}

var baseUrl = EnvLoader.Get(env, "DISCORD_LLM_BASE_URL", EnvLoader.Get(env, "LM_STUDIO_BASE_URL", "http://localhost:1234/v1"));
var apiKey = EnvLoader.Get(env, "DISCORD_LLM_API_KEY", EnvLoader.Get(env, "LM_STUDIO_API_KEY", "lm-studio"));
var embedBaseUrl = EnvLoader.Get(env, "EMBEDDING_BASE_URL", baseUrl);
var embedApiKey = EnvLoader.Get(env, "EMBEDDING_API_KEY", apiKey);
var llmTimeoutSec = ParseDouble(EnvLoader.Get(env, "DISCORD_LLM_TIMEOUT_SEC", "180"), 180.0);
var persistModel = ParseBool(EnvLoader.Get(env, "DISCORD_MODEL_PERSIST", "true"));
var modelId = EnvLoader.Get(env, "DISCORD_LLM_MODEL",
    EnvLoader.Get(env, "DISCORD_MODEL",
        EnvLoader.Get(env, "STUDENT_REF_MODEL", "mikguk-pulse-v3-cream")));
var embedModel = EnvLoader.Get(env, "EMBEDDING_MODEL", "");

var strictCallOnly = ParseBool(EnvLoader.Get(env, "DISCORD_STRICT_CALL_ONLY", EnvLoader.Get(env, "STRICT_CALL_ONLY", "true")));
var allowWakeword = ParseBool(EnvLoader.Get(env, "DISCORD_ALLOW_WAKEWORD", "false"));
var activeTimeoutSec = ParseDouble(EnvLoader.Get(env, "DISCORD_ACTIVE_TIMEOUT_SEC", "180"), 180.0);
var rateLimitPerMin = ParseInt(EnvLoader.Get(env, "DISCORD_RATE_LIMIT_PER_MIN", "6"), 6);
var channelCooldownSec = ParseDouble(EnvLoader.Get(env, "DISCORD_CHANNEL_COOLDOWN_SEC", "1.0"), 1.0);
var debounceSec = ParseDouble(EnvLoader.Get(env, "MIKGUK_DEBOUNCE_SEC", "1.5"), 1.5);
var debounceMs = Math.Max(0, (int)Math.Round(debounceSec * 1000.0));
var gatewayEnabled = ParseBool(EnvLoader.Get(env, "GATEWAY_ENABLED", "false"));
var gatewayBaseUrl = EnvLoader.Get(env, "GATEWAY_BASE_URL", "http://127.0.0.1:8089/v1");
var gatewayApiKey = EnvLoader.Get(env, "GATEWAY_API_KEY", "local");
var gatewayModel = EnvLoader.Get(env, "GATEWAY_MODEL", "gemma-4-e2b-it");
var gatewayTimeoutMs = ParseInt(EnvLoader.Get(env, "GATEWAY_TIMEOUT_MS", "8000"), 8000);
var postTurnEnabled = ParseBool(EnvLoader.Get(env, "POST_TURN_ENABLED", gatewayEnabled ? "true" : "false"));
var postTurnTimeoutMs = ParseInt(EnvLoader.Get(env, "POST_TURN_TIMEOUT_MS", "12000"), 12000);
var allowedChannels = DiscordMessageHelpers.ParseAllowedChannels(
    EnvLoader.Get(env, "DISCORD_ALLOWED_CHANNELS", EnvLoader.Get(env, "ALLOWED_CHANNELS", "")));

var persona = PersonaConfig.LoadFromRoot(root, preferDiscord: true);
var toolsPolicy = ToolsPolicy.LoadFromRoot(root, preferDiscord: true);
var masterId = EnvLoader.Get(env, "MASTER_DISCORD_ID", persona.Master?.DiscordId ?? string.Empty);

var defaultMemDir = File.Exists(Path.Combine(root, "memory", "miku_self.db"))
    ? Path.Combine(root, "memory")
    : Path.Combine(root, "memory", "discord");
var memoryDir = EnvLoader.Get(env, "MIKGUK_MEMORY_DIR", defaultMemDir);
var rlhfDir = Path.Combine(root, "logs");
var vocaloidDbPath = File.Exists(Path.Combine(memoryDir, "vocaloid_kb.db"))
    ? Path.Combine(memoryDir, "vocaloid_kb.db")
    : Path.Combine(root, "memory", "vocaloid_kb.db");

var activeModelPath = Path.Combine(memoryDir, "active_model.json");
var routerController = new LlamaRouterController(baseUrl, apiKey, activeModelPath, embedModelId: embedModel);
if (persistModel)
{
    var persistedModel = routerController.ReadActiveModelState();
    if (!string.IsNullOrWhiteSpace(persistedModel))
        modelId = persistedModel;
}

Console.WriteLine($"[Mikguk.Discord] root={root} memory={memoryDir} llm={baseUrl} embed={embedBaseUrl} model={modelId} vocaloidKb={File.Exists(vocaloidDbPath)} gateway={gatewayEnabled}({gatewayModel}) postTurn={postTurnEnabled}");

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton<IEmbedderClient>(_ => new EmbedderClient(embedBaseUrl, embedApiKey, embedModel));
builder.Services.AddSingleton<ILlmClient>(_ => new LlmClient(baseUrl, apiKey, timeout: TimeSpan.FromSeconds(llmTimeoutSec)));
builder.Services.AddSingleton(_ => routerController);
builder.Services.AddSingleton(_ => WebSearchProviderFactory.CreateFromEnv(env));
builder.Services.AddSingleton(sp => new UserMemoryManager(memoryDir, sp.GetRequiredService<IEmbedderClient>()));
builder.Services.AddSingleton(_ => new ChannelSessionManager(
    activeTimeoutSec: activeTimeoutSec,
    allowWakewordInStandby: allowWakeword,
    strictCallOnly: strictCallOnly));
builder.Services.AddSingleton(_ => new UserRateLimiter(rateLimitPerMin, channelCooldownSec));
builder.Services.AddSingleton(_ => new ChannelContextBuffer(maxLen: 16));
builder.Services.AddSingleton(_ => File.Exists(vocaloidDbPath) ? new VocaloidKnowledgeRepository(vocaloidDbPath, readOnly: true) : null!);
var gatewayLock = new SemaphoreSlim(1, 1);
var gatewayHttp = (gatewayEnabled || postTurnEnabled)
    ? new LlmClient(gatewayBaseUrl, gatewayApiKey, timeout: TimeSpan.FromMilliseconds(Math.Max(15000, Math.Max(gatewayTimeoutMs, postTurnTimeoutMs) + 2000)))
    : null;
builder.Services.AddSingleton(_ => gatewayEnabled && gatewayHttp is not null
    ? new PreTurnGatewayClient(gatewayHttp, gatewayModel, gatewayTimeoutMs, gatewayLock)
    : null!);
builder.Services.AddSingleton(_ => postTurnEnabled && gatewayHttp is not null
    ? new PostTurnGatewayClient(gatewayHttp, gatewayModel, postTurnTimeoutMs, gatewayLock)
    : null!);
builder.Services.AddSingleton(_ => postTurnEnabled
    ? new PostTurnJobQueue(Path.Combine(memoryDir, "post_turn_queue.db"))
    : null!);
builder.Services.AddSingleton(_ => new BotRuntimeOptions(masterId));
builder.Services.AddSingleton(_ => new SemaphoreSlim(1, 1));
builder.Services.AddSingleton(sp =>
{
    var search = sp.GetRequiredService<IWebSearchProvider>();
    return new ToolRegistry(toolsPolicy,
    [
        new WebSearchTool(search),
        new WeatherNewsTool(search),
        new TimerMemoTool(),
    ]);
});
builder.Services.AddSingleton(sp => new BackgroundJobsWorker(
    sp.GetRequiredService<ILlmClient>(),
    sp.GetRequiredService<UserMemoryManager>(),
    () => sp.GetRequiredService<DiscordMikgukEngine>().ModelId,
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<BackgroundJobsWorker>>(),
    sp.GetRequiredService<SemaphoreSlim>(),
    () => sp.GetRequiredService<DiscordMikgukEngine>().ActiveLiveTurns,
    sp.GetService<PostTurnGatewayClient>(),
    sp.GetService<PostTurnJobQueue>(),
    rlhfDir));
builder.Services.AddHostedService(sp => sp.GetRequiredService<BackgroundJobsWorker>());
builder.Services.AddSingleton(sp =>
{
    var worker = sp.GetRequiredService<BackgroundJobsWorker>();
    return new DiscordMikgukEngine(
        sp.GetRequiredService<ILlmClient>(),
        persona,
        sp.GetRequiredService<UserMemoryManager>(),
        modelId,
        rlhfDir,
        sp.GetService<VocaloidKnowledgeRepository>(),
        sp.GetRequiredService<IWebSearchProvider>(),
        sp.GetRequiredService<UserRateLimiter>(),
        sp.GetRequiredService<ChannelContextBuffer>(),
        enqueueSummary: job => worker.EnqueueSummary(job),
        enqueueWeather: job => worker.EnqueueWeatherRefresh(job),
        embedder: sp.GetRequiredService<IEmbedderClient>(),
        llmLock: sp.GetRequiredService<SemaphoreSlim>(),
        toolsPolicy: toolsPolicy,
        toolRegistry: sp.GetRequiredService<ToolRegistry>(),
        gateway: sp.GetService<PreTurnGatewayClient>(),
        enqueuePostTurn: p => worker.EnqueuePostTurn(p));
});
builder.Services.AddSingleton(sp => new MikgukDiscordService(
    sp.GetRequiredService<DiscordMikgukEngine>(),
    sp.GetRequiredService<ChannelSessionManager>(),
    sp.GetRequiredService<UserMemoryManager>(),
    sp.GetRequiredService<BotRuntimeOptions>(),
    sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<MikgukDiscordService>>(),
    allowedChannels,
    debounceMs: debounceMs,
    presenceWatcher: sp.GetRequiredService<PresenceWatcherService>()));

builder.Services.AddSingleton<PresenceWatcherService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PresenceWatcherService>());

builder.Services
    .AddDiscordGateway(options =>
    {
        options.Token = token;
        options.Intents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.DirectMessages |
                          GatewayIntents.MessageContent | GatewayIntents.GuildMessageReactions;
    })
    .AddApplicationCommands();

var host = builder.Build();
host.AddModules(typeof(MikgukSlashCommands).Assembly);

var gateway = host.Services.GetRequiredService<GatewayClient>();
var botService = host.Services.GetRequiredService<MikgukDiscordService>();
var presenceWatcher = host.Services.GetRequiredService<PresenceWatcherService>();
gateway.Ready += _ =>
{
    botService.SetBotId(gateway.Id);
    presenceWatcher.MarkReady();
    return ValueTask.CompletedTask;
};
gateway.MessageCreate += msg => botService.HandleMessageCreateAsync(msg, gateway);
gateway.MessageReactionAdd += botService.HandleReactionAddAsync;

var engineInstance = host.Services.GetRequiredService<DiscordMikgukEngine>();
var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStopping.Register(() =>
{
    try
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        engineInstance.FlushPendingSummariesAsync(cts.Token).GetAwaiter().GetResult();
    }
    catch { /* best effort flush */ }
});

await host.RunAsync();

static string? GetArgValue(string[] a, string flag)
{
    for (var i = 0; i < a.Length - 1; i++)
    {
        if (string.Equals(a[i], flag, StringComparison.OrdinalIgnoreCase))
            return a[i + 1];
    }
    return null;
}

static bool ParseBool(string raw) =>
    raw.Equals("true", StringComparison.OrdinalIgnoreCase) || raw == "1";

static int ParseInt(string raw, int fallback) =>
    int.TryParse(raw, out var v) ? v : fallback;

static double ParseDouble(string raw, double fallback) =>
    double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
