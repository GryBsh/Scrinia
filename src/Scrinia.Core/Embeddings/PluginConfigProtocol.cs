using System.Text;

namespace Scrinia.Core.Embeddings;

/// <summary>
/// The host↔plugin configuration contract. Single source of truth for which config
/// keys the CLI host forwards to the embeddings plugin child process, which of them
/// are secrets, and how a secret key maps to an environment-variable name.
///
/// Secrets travel to the child via its environment, never via argv — a process command
/// line is world-readable on the local host (ps / Task Manager / /proc/&lt;pid&gt;/cmdline).
/// </summary>
public static class PluginConfigProtocol
{
    /// <summary>Config keys the host forwards to the plugin child process.</summary>
    public static readonly IReadOnlyList<string> Keys =
    [
        "Scrinia:Embeddings:Provider",
        "Scrinia:Embeddings:Hardware",
        "Scrinia:Embeddings:SemanticWeight",
        "Scrinia:Embeddings:OllamaBaseUrl",
        "Scrinia:Embeddings:OllamaModel",
        "Scrinia:Embeddings:OpenAiApiKey",
        "Scrinia:Embeddings:OpenAiModel",
        "Scrinia:Embeddings:OpenAiBaseUrl",
        // The chunking keys must travel too. They are baked into the active embedding signature
        // (ChunkedSignature.Compose), so a host and a plugin that disagree about them disagree
        // about which vectors are valid — and without them the out-of-process plugin silently
        // ignored `scri config Scrinia:Embeddings:ChunkSize` end to end.
        "Scrinia:Embeddings:ChunkSize",
        "Scrinia:Embeddings:ChunkOverlap",
        "Scrinia:Embeddings:MaxChunksPerMemory",
    ];

    /// <summary>Reads embedding options from the keys allowed across the process boundary.</summary>
    public static EmbeddingOptions BuildOptions(Func<string, string?> getConfig, Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(getConfig);

        var result = EmbeddingOptionsReader.Read(
            key => Keys.Contains(key, StringComparer.OrdinalIgnoreCase) ? getConfig(key) : null);
        foreach (var diagnostic in result.Diagnostics)
            warn?.Invoke($"{diagnostic.Key}: {diagnostic.Code} (expected {diagnostic.ExpectedType}).");

        return result.Options;
    }

    /// <summary>
    /// The explicit set of config keys that are secrets — they must travel to the plugin child
    /// process via its environment, never via argv (which is world-readable). This is the primary
    /// guard: any key named here is secret regardless of how it is spelled. The <c>ApiKey</c> suffix
    /// check in <see cref="IsSecret"/> is a secondary backstop for future keys ending in "ApiKey"
    /// that someone forgot to add here — it must never be relied on alone.
    /// </summary>
    private static readonly HashSet<string> KnownSecretKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "Scrinia:Embeddings:OpenAiApiKey",
    };

    /// <summary>
    /// A key is a secret when it is in <see cref="KnownSecretKeys"/> (the primary, explicit guard)
    /// or still ends in <c>ApiKey</c> (a secondary backstop for future *ApiKey keys).
    /// </summary>
    public static bool IsSecret(string key) =>
        KnownSecretKeys.Contains(key) ||
        key.EndsWith("ApiKey", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Deterministic, collision-safe environment-variable name for a config key:
    /// <c>SCRINIA_PLUGIN_CFG__</c> + the key uppercased with every character outside
    /// <c>[A-Z0-9]</c> replaced by <c>_</c>. Example:
    /// <c>Scrinia:Embeddings:OpenAiApiKey</c> → <c>SCRINIA_PLUGIN_CFG__SCRINIA_EMBEDDINGS_OPENAIAPIKEY</c>.
    /// </summary>
    public static string EnvVarName(string key)
    {
        var sb = new StringBuilder("SCRINIA_PLUGIN_CFG__");
        foreach (char c in key.ToUpperInvariant())
            sb.Append(c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') ? c : '_');
        return sb.ToString();
    }

    /// <summary>
    /// Reads secret config values from the environment into <paramref name="configValues"/>.
    /// For each secret key, if <paramref name="getEnv"/> returns a non-null value for its
    /// mapped env var, that value is written to <paramref name="configValues"/> under the
    /// canonical key. Plugin-side counterpart to the host's secret-environment build.
    /// </summary>
    public static void ApplySecretEnvironment(
        IDictionary<string, string> configValues, Func<string, string?> getEnv)
    {
        foreach (var key in Keys)
        {
            if (!IsSecret(key)) continue;
            var val = getEnv(EnvVarName(key));
            if (val is not null)
                configValues[key] = val;
        }
    }
}
