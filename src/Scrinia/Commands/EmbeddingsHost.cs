using Scrinia.Core;
using Scrinia.Core.Configuration;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Search;
using Scrinia.Services;

namespace Scrinia.Commands;

/// <summary>
/// Embeddings and plugin lifecycle for the CLI process. Extracted from the former
/// <c>WorkspaceSetup</c> composition root so that type owns only workspace identity.
/// All members take the workspace root explicitly rather than reading a process-wide
/// accessor, which keeps the host independently testable.
/// </summary>
internal static class EmbeddingsHost
{
    private static readonly SemaphoreSlim LegacyGate = new(1, 1);
    // Ambient callers can retain published contributors without an operation lease. Only
    // terminal cleanup can retire their sessions, even after a later load replaces the defaults.
    private static readonly List<EmbeddingSession> LegacySessions = [];
    private static readonly AsyncLocal<EmbeddingProviderOverride?> _embeddingProviderOverride = new();

    /// <summary>Temporarily replaces provider discovery for an isolated test flow.</summary>
    internal static IDisposable OverrideEmbeddingProviderForTest(IEmbeddingProvider? provider)
    {
        EmbeddingProviderOverride? prior = _embeddingProviderOverride.Value;
        _embeddingProviderOverride.Value = new EmbeddingProviderOverride(provider);
        return new RestoreEmbeddingProviderOverride(prior);
    }

    private sealed record EmbeddingProviderOverride(IEmbeddingProvider? Provider);

    private sealed class RestoreEmbeddingProviderOverride(EmbeddingProviderOverride? prior) : IDisposable
    {
        public void Dispose() => _embeddingProviderOverride.Value = prior;
    }

    /// <summary>Publishes the legacy ambient pipeline. Explicit runtimes use their own fixed services.</summary>
    internal static Task LoadPluginsAsync(string workspaceRoot, CancellationToken ct = default) =>
        LoadPluginsAsync(workspaceRoot, null, ct);

    internal static async Task LoadPluginsAsync(string workspaceRoot, RuntimeDependency<IEmbeddingProvider>? provider, CancellationToken ct)
    {
        if (_embeddingProviderOverride.Value is not null) return;
        string root = WorkspaceAdmission.CanonicalRoot(workspaceRoot);
        await LegacyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var session = await EmbeddingSession.CreateLegacyAsync(root, MemoryStoreContext.Current,
                key => WorkspaceRuntimeFactory.GetConfigValue(root, key),
                provider is null ? null : new(Provider: provider), ct).ConfigureAwait(false);
            LegacySessions.Add(session);
            if (!session.PreserveLegacySearchOnFallback || SearchContributorContext.Default is null)
                SearchContributorContext.Default = session.SearchContributor;
            EntityGraphScoreContext.Default = session.EntityContributor;
            MemoryEventSinkContext.Default = session.EventSink;
        }
        finally { LegacyGate.Release(); }
    }

    // Process-exit fallback or a test that has settled its raw ambient consumers.
    internal static async Task CloseLegacySessionsAsync()
    {
        await LegacyGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var retiring = new RuntimeResources();
            foreach (var session in LegacySessions) retiring.Created(session);
            LegacySessions.Clear();
            await retiring.DisposeAsync(published: true).ConfigureAwait(false);
        }
        finally { LegacyGate.Release(); }
    }

    internal static async Task<EmbeddingReindexer.Result?> ForceReindexAsync(string workspaceRoot, CancellationToken ct = default)
    {
        var store = MemoryStoreContext.Current;
        if (store is null)
        {
            Console.Error.WriteLine("[scrinia:warn] Reindex skipped: workspace not configured. Run `scri setup` first.");
            return null;
        }

        string root = WorkspaceAdmission.CanonicalRoot(workspaceRoot);
        WorkspaceRuntimeFactory.ValidateRoot(root, store);
        if (_embeddingProviderOverride.Value is { } injected)
        {
            if (injected.Provider is null) return null;
            // Borrow the injected provider for just this invocation, skipping startup reindex.
            await using var session = await EmbeddingSession.CreateLegacyAsync(root, null,
                key => WorkspaceRuntimeFactory.GetConfigValue(root, key),
                new(Provider: new(injected.Provider)), ct).ConfigureAwait(false);
            return await session.ForceReindexAsync(store, ct).ConfigureAwait(false);
        }
        await LegacyGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var active = LegacySessions.FindLast(session =>
                string.Equals(session.Root, root, WorkspaceRuntimeFactory.RootComparison));
            if (active is not null)
                return await active.ForceReindexAsync(store, ct).ConfigureAwait(false);
            Console.Error.WriteLine("[scrinia:warn] Reindex skipped: no embedding provider is available. Run `scri setup` first.");
            return null;
        }
        finally { LegacyGate.Release(); }
    }

    /// <summary>True when <paramref name="provider"/> is one of the network-backed providers
    /// — i.e. anything that talks to a remote/local HTTP endpoint rather than loading a
    /// model in-process. Used to decide whether the Vulkan plugin should be skipped.</summary>
    internal static bool IsHttpEmbeddingsProvider(string provider) =>
        provider.Equals("ollama", StringComparison.OrdinalIgnoreCase)
        || provider.Equals("openai", StringComparison.OrdinalIgnoreCase)
        || provider.Equals("voyageai", StringComparison.OrdinalIgnoreCase)
        || provider.Equals("azure", StringComparison.OrdinalIgnoreCase)
        || provider.Equals("google", StringComparison.OrdinalIgnoreCase);

    internal static void InstallEmbeddingEventSinks(
        IMemoryEventSink eventHandler, IMemoryEventSink entityTypingHandler)
    {
        ArgumentNullException.ThrowIfNull(eventHandler);
        ArgumentNullException.ThrowIfNull(entityTypingHandler);

        MemoryEventSinkContext.InstallDefault(
            new MaintenanceEventSink(),
            entityTypingHandler,
            eventHandler);
    }

    /// <summary>
    /// Checks whether the embeddings plugin exe is on disk. Used to decide whether to skip
    /// the built-in Model2Vec init — when the plugin is installed it will own embeddings.
    /// </summary>
    internal static bool IsEmbeddingsPluginInstalled() => ResolveEmbeddingsPluginExe() is not null;

    /// <summary>
    /// Resolves the embeddings plugin executable through the mandatory
    /// <c>SCRINIA_HOME/plugins/&lt;plugin&gt;/&lt;version&gt;/&lt;rid&gt;/</c> hierarchy — never the
    /// executable-relative <c>AppContext.BaseDirectory/plugins</c> tree the pre-fix discovery scanned.
    /// Reads the configured plugin name and compatible version from config, then locates the plugin's
    /// own executable inside the resolved version/RID directory.
    /// </summary>
    internal static string? ResolveEmbeddingsPluginExe() => ResolveEmbeddingsPluginExe(WorkspaceSetup.GetConfigValue);

    internal static string? ResolveEmbeddingsPluginExe(Func<string, string?> resolve)
    {
        string pluginName = resolve("plugins:embeddings") ?? "scri-plugin-embeddings";
        string? version = resolve("plugins:embeddings:version");

        PluginDirectoryResult resolution = ResolvePluginDirectory(pluginName, version);
        if (resolution.PluginDir is null)
        {
            return null;
        }

        string ext = OperatingSystem.IsWindows() ? ".exe" : "";
        string exe = Path.Combine(resolution.PluginDir, $"{pluginName}{ext}");
        return File.Exists(exe) ? exe : null;
    }

    /// <summary>
    /// The outcome of resolving the mandatory plugin discovery path: the resolved
    /// <c>SCRINIA_HOME/plugins/&lt;plugin&gt;/&lt;version&gt;/&lt;rid&gt;/</c> directory (or
    /// <c>null</c> when the plugin is absent or rejected), whether the resolution degraded because the
    /// current RID was unavailable, and a diagnostic naming the searched hierarchy and <c>SCRINIA_HOME</c>.
    /// </summary>
    internal sealed record PluginDirectoryResult(string? PluginDir, bool Degraded, string Diagnostics);

    /// <summary>
    /// Resolves the plugin executable directory through the mandatory
    /// <c>SCRINIA_HOME/plugins/&lt;plugin&gt;/&lt;version&gt;/&lt;rid&gt;/</c> hierarchy for the given
    /// plugin name and configured version, selecting the compatible version and current RID
    /// deterministically and proving containment inside <c>SCRINIA_HOME</c>.
    ///
    /// <para>There is no flat fallback: a <c>plugins/&lt;plugin&gt;&lt;ext&gt;</c>,
    /// <c>plugins/&lt;plugin&gt;/&lt;plugin&gt;</c>, or executable-relative path is never accepted.</para>
    /// </summary>
    internal static PluginDirectoryResult ResolvePluginDirectory(string pluginName, string? configuredVersion)
    {
        string home = UserHome.Resolve();
        string hierarchy = $"SCRINIA_HOME/plugins/{pluginName}/<version>/<rid>/";
        string pluginRoot = Path.Combine(home, "plugins", pluginName);
        string diagnostics =
            $"embeddings plugin not found under {hierarchy} (searched {pluginRoot}; SCRINIA_HOME={home})";

        if (!IsSafeSegment(pluginName) ||
            (configuredVersion is not null && configuredVersion.Length > 0 && !IsSafeSegment(configuredVersion)))
        {
            return new PluginDirectoryResult(null, false, diagnostics);
        }

        if (!Directory.Exists(pluginRoot))
        {
            return new PluginDirectoryResult(null, false, diagnostics);
        }

        string? version = SelectCompatibleVersion(pluginRoot, configuredVersion);
        if (version is null)
        {
            return new PluginDirectoryResult(null, false, diagnostics);
        }

        string versionDir = Path.Combine(pluginRoot, version);
        (string? ridDir, bool degraded) = SelectRidDirectory(versionDir);
        if (ridDir is null)
        {
            return new PluginDirectoryResult(null, false, diagnostics);
        }

        // Fail closed: the resolved directory must live inside SCRINIA_HOME — a plugin name or version
        // carrying a traversal segment can never escape the home into an arbitrary directory.
        if (!PathContainment.IsWithin(home, ridDir))
        {
            return new PluginDirectoryResult(null, false, diagnostics);
        }

        diagnostics = degraded
            ? $"embeddings plugin degraded to {ridDir} (current RID {CurrentRid()} absent under {versionDir}) " +
              $"under mandatory {hierarchy} at SCRINIA_HOME={home}"
            : $"embeddings plugin at {ridDir} under mandatory {hierarchy} at SCRINIA_HOME={home}";
        return new PluginDirectoryResult(ridDir, degraded, diagnostics);
    }

    private static bool IsSafeSegment(string segment) =>
        !string.IsNullOrEmpty(segment)
        && !segment.Contains(Path.DirectorySeparatorChar)
        && !segment.Contains(Path.AltDirectorySeparatorChar)
        && segment != "..";

    private static string CurrentRid() => EmbeddingsRuntimeIdentity.CurrentRid;

    /// <summary>
    /// Selects the version directory to use: the configured version when it is installed, otherwise the
    /// highest installed version directory (deterministic, semver-ordered). Returns <c>null</c> when no
    /// installable version directory exists.
    /// </summary>
    private static string? SelectCompatibleVersion(string pluginRoot, string? configuredVersion)
    {
        if (!string.IsNullOrEmpty(configuredVersion))
        {
            string configuredDir = Path.Combine(pluginRoot, configuredVersion);
            if (Directory.Exists(configuredDir))
            {
                return configuredVersion;
            }
        }

        Version? best = null;
        string? bestDir = null;
        foreach (string dir in Directory.EnumerateDirectories(pluginRoot))
        {
            string? name = Path.GetFileName(dir);
            if (name is null || !Version.TryParse(name, out Version? parsed) || parsed is null) continue;
            if (best is null || parsed.CompareTo(best) > 0)
            {
                best = parsed;
                bestDir = dir;
            }
        }

        return bestDir;
    }

    /// <summary>
    /// Selects the RID directory to use: the current platform RID when installed, otherwise the single
    /// available RID directory (degraded), otherwise <c>null</c>.
    /// </summary>
    private static (string? ridDir, bool degraded) SelectRidDirectory(string versionDir)
    {
        string currentRid = CurrentRid();
        string ridDir = Path.Combine(versionDir, currentRid);
        if (Directory.Exists(ridDir))
        {
            return (ridDir, false);
        }

        string[] ridDirs = Directory.EnumerateDirectories(versionDir).ToArray();
        return ridDirs.Length is 1 ? (ridDirs[0], true) : (null, false);
    }

    /// <summary>Reads the effective workspace embedding settings.</summary>
    internal static EmbeddingOptions BuildEmbeddingOptions() => BuildEmbeddingOptions(WorkspaceSetup.GetConfigValue);

    internal static EmbeddingOptions BuildEmbeddingOptions(Func<string, string?> resolve)
    {
        var result = EmbeddingOptionsReader.Read(resolve);
        foreach (var diagnostic in result.Diagnostics)
        {
            Console.Error.WriteLine(
                $"[scrinia:warn] {diagnostic.Key}: {diagnostic.Code} (expected {diagnostic.ExpectedType}).");
        }

        return result.Options;
    }
}
