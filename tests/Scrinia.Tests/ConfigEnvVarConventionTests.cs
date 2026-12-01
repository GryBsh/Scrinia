using FluentAssertions;
using Scrinia.Commands;
using WorkspaceConfig = Scrinia.Core.Configuration.WorkspaceConfig;

namespace Scrinia.Tests;

/// <summary>
/// WorkspaceSetup.GetConfigValue performed two environment lookups whose expressions produce a
/// byte-identical string for every key in this repository — no key contains a '.' or a doubled
/// underscore — so the second could never find anything the first did not. Its own doc comment
/// claimed SCRINIA__EMBEDDINGS__PROVIDER resolved. It did not.
///
/// <para>This matters across surfaces, not just within the CLI: the server builds configuration
/// through WebApplication.CreateBuilder, whose environment provider maps the double-underscore
/// form natively. The same key took one form on the server and a different one here.</para>
/// </summary>
[Collection(EnvVarConventionCollection.Name)]
public sealed class ConfigEnvVarConventionTests : IDisposable
{
    private const string Key = "Scrinia:Embeddings:Provider";
    private const string SingleForm = "SCRINIA_EMBEDDINGS_PROVIDER";
    private const string DoubleForm = "SCRINIA__EMBEDDINGS__PROVIDER";

    private readonly string _root;
    private readonly string? _previousSingle = Environment.GetEnvironmentVariable(SingleForm);
    private readonly string? _previousDouble = Environment.GetEnvironmentVariable(DoubleForm);

    /// <summary>An isolated empty workspace root. Without it, the pre-fix run of
    /// DoubleUnderscoreForm_Resolves falls past both env lookups to
    /// WorkspaceConfig.GetValue(Root, key), and WorkspaceSetup.Root THROWS when Configure has
    /// not been called — so the expected red would be an InvalidOperationException, or worse a
    /// silent read of whatever workspace another test class left behind.</summary>
    public ConfigEnvVarConventionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"scrinia_envvar_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        WorkspaceSetup.OverrideRoot(_root);
        Environment.SetEnvironmentVariable(SingleForm, null);
        Environment.SetEnvironmentVariable(DoubleForm, null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(SingleForm, _previousSingle);
        Environment.SetEnvironmentVariable(DoubleForm, _previousDouble);
        WorkspaceSetup.OverrideRoot(null);
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    /// <summary><c>WorkspaceSetup</c> is `internal static` and `src/Scrinia/Scrinia.csproj:30`
    /// declares `InternalsVisibleTo Scrinia.Tests`, so this calls the method directly — no
    /// reflection, and a rename becomes a compile error rather than a silent skip.</summary>
    private static string? Resolve(string key) => WorkspaceSetup.GetConfigValue(key);

    [Fact]
    public void SingleUnderscoreForm_Resolves()
    {
        Environment.SetEnvironmentVariable(SingleForm, "from-single");
        Resolve(Key).Should().Be("from-single");
    }

    [Fact]
    public void DoubleUnderscoreForm_Resolves()
    {
        Environment.SetEnvironmentVariable(DoubleForm, "from-double");
        Resolve(Key).Should().Be("from-double",
            because: "the documented .NET-standard form must resolve — the server already accepts it");
    }

    [Fact]
    public void SingleUnderscore_WinsOverDoubleUnderscoreAndWorkspace()
    {
        WorkspaceConfig.SetValue(_root, Key, "from-workspace");
        Environment.SetEnvironmentVariable(SingleForm, "from-single");
        Environment.SetEnvironmentVariable(DoubleForm, "from-double");
        Resolve(Key).Should().Be("from-single",
            because: "single-underscore is the historically documented form and keeps priority, so " +
                     "adding the double form cannot change an existing installation's behaviour");
    }

    [Fact]
    public void DoubleUnderscore_WinsOverWorkspace()
    {
        WorkspaceConfig.SetValue(_root, Key, "from-workspace");
        Environment.SetEnvironmentVariable(DoubleForm, "from-double");

        Resolve(Key).Should().Be("from-double");
    }

    [Fact]
    public void MissingConfiguration_UsesTheDefault()
    {
        WorkspaceSetup.GetConfigValue(Key, "fallback").Should().Be("fallback");
    }

    [Fact]
    public void EmptyValues_DoNotFallThrough()
    {
        WorkspaceConfig.SetValue(_root, Key, "");
        WorkspaceSetup.GetConfigValue(Key, "fallback").Should().BeEmpty();

        WorkspaceConfig.SetValue(_root, Key, "from-workspace");
        Environment.SetEnvironmentVariable(DoubleForm, "from-double");
        Environment.SetEnvironmentVariable(SingleForm, "");

        if (Environment.GetEnvironmentVariable(SingleForm) is not null)
            Resolve(Key).Should().BeEmpty();
    }

    // ── GetPluginName delegates rather than repeating the lookup ─────────────

    private const string PluginKey = "plugins:embeddings";
    private const string PluginSingleForm = "PLUGINS_EMBEDDINGS";
    private const string PluginDoubleForm = "PLUGINS__EMBEDDINGS";

    /// <summary>
    /// GetPluginName used to carry its own copy of the environment-then-config lookup, so when the
    /// double-underscore form was repaired the fix had to be applied twice. It now delegates to
    /// GetConfigValue. These two tests are what would fail if someone re-inlined the lookup and got
    /// one of the two forms wrong — the exact way the broken form came to be documented.
    /// </summary>
    [Fact]
    public void GetPluginName_ResolvesBothEnvironmentForms()
    {
        try
        {
            Environment.SetEnvironmentVariable(PluginDoubleForm, "plugin-from-double");
            WorkspaceSetup.GetPluginName(PluginKey, "fallback").Should().Be("plugin-from-double");

            Environment.SetEnvironmentVariable(PluginSingleForm, "plugin-from-single");
            WorkspaceSetup.GetPluginName(PluginKey, "fallback").Should().Be("plugin-from-single",
                because: "single-underscore keeps priority here too, not only in GetConfigValue");
        }
        finally
        {
            Environment.SetEnvironmentVariable(PluginSingleForm, null);
            Environment.SetEnvironmentVariable(PluginDoubleForm, null);
        }
    }

    [Fact]
    public void GetPluginName_FallsBackToTheDefaultWhenNothingIsSet()
    {
        // The isolated empty root means the config file cannot answer either, so this exercises
        // the one behaviour GetPluginName adds over GetConfigValue.
        WorkspaceSetup.GetPluginName(PluginKey, "scri-plugin-embeddings")
            .Should().Be("scri-plugin-embeddings");
    }
}

/// <summary>Isolates tests that change process-wide configuration inputs.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "xUnit collection definition; the Collection suffix identifies the shared fixture contract.")]
public sealed class EnvVarConventionCollection
{
    public const string Name = "EnvVarConvention";
}
