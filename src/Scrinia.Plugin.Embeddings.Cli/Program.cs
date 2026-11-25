using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Server;
using Scrinia.Core.Configuration;
using Scrinia.Core.Embeddings;
using Scrinia.Plugin.Embeddings;
using Scrinia.Plugin.Embeddings.Cli;

// -- Parse args --
string? dataDir = null;
string? modelsDir = null;
var configValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--data-dir" && i + 1 < args.Length)
        dataDir = args[++i];
    else if (args[i] == "--models-dir" && i + 1 < args.Length)
        modelsDir = args[++i];
    else if (args[i] == "--config" && i + 1 < args.Length)
    {
        var kv = args[++i];
        int eq = kv.IndexOf('=');
        if (eq > 0)
            configValues[kv[..eq]] = kv[(eq + 1)..];
    }
}

// Secret config (API keys) arrives via the environment, never argv (Stream 5 S1).
PluginConfigProtocol.ApplySecretEnvironment(configValues, Environment.GetEnvironmentVariable);

string scriniaHome = UserHome.Resolve();

modelsDir ??= Path.Combine(scriniaHome, "models");
VerifiedModelDownloader.PrepareModelDirectory(modelsDir);

dataDir ??= Path.Combine(scriniaHome, "plugins", "scri-plugin-embeddings", "data");
dataDir = Path.GetFullPath(dataDir);
Directory.CreateDirectory(dataDir);

// -- Initialize Vulkan embeddings --
ILogger logger = NullLogger.Instance;
string embeddingsDir = Path.Combine(dataDir, "embeddings");
Directory.CreateDirectory(embeddingsDir);

// Every forwarded key is parsed by PluginConfigProtocol.BuildOptions — the plugin-side half of
// the same contract the host used to build these arguments — so the two ends cannot drift. It
// also applies the ChunkOverlap and MaxChunksPerMemory guardrails, either of which would
// otherwise be a startup crash in this child process.
var options = PluginConfigProtocol.BuildOptions(
    key => configValues.GetValueOrDefault(key),
    warning => Console.Error.WriteLine($"[scrinia:warn] {warning}"));

IEmbeddingProvider provider;

if (VulkanModelManager.IsModelAvailable(modelsDir))
{
    string modelPath = VulkanModelManager.GetModelPath(modelsDir);
    provider = VulkanEmbeddingProvider.Create(modelPath, 384, logger);
}
else
{
    Console.Error.WriteLine("[scrinia:warn] GGUF model not found. Run setup to download it.");
    provider = new NullEmbeddingProvider();
}

// Sign the store with the active provider's signature (null when unavailable — non-destructive).
var vectorStore = new VectorStore(embeddingsDir, ChunkedSignature.ForProvider(provider, options));

Console.Error.WriteLine($"[scrinia:info] Embeddings plugin started (provider={provider.GetType().Name})");

// -- MCP server --
// Load startup settings without a recursive configuration watcher over the CWD.
var builder = Host.CreateApplicationBuilder(["--hostBuilder:reloadConfigOnChange=false"]);
builder.Logging.ClearProviders();
builder.Logging.SetMinimumLevel(LogLevel.Warning);

builder.Services.AddSingleton(vectorStore);
builder.Services.AddSingleton(provider);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(new MemoryVectorIndexer(
    provider, vectorStore, NullLogger.Instance, options));

string pluginVersion = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
    ?.InformationalVersion.Split('+')[0] ?? "unknown";
builder.Services
    .AddMcpServer(mcp => mcp.ServerInfo = new() { Name = "scrinia-plugin-embeddings", Version = pluginVersion })
    .WithStdioServerTransport()
    .WithTools<EmbeddingsTools>();

await builder.Build().RunAsync();
