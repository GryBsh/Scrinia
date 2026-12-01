using FluentAssertions;
using Scrinia.Core.Embeddings;
using Scrinia.Services;
using Xunit;

namespace Scrinia.Tests;

public class PluginSecretTransportTests
{
    private const string SecretKey = "Scrinia:Embeddings:OpenAiApiKey";
    private const string SecretVal = "sk-super-secret-value";

    private static Func<string, string?> Config() => key => key switch
    {
        SecretKey => SecretVal,
        "Scrinia:Embeddings:Provider" => "openai",
        _ => null,
    };

    [Fact]
    public void IsSecret_TrueForApiKeys_FalseForOthers()
    {
        PluginConfigProtocol.IsSecret(SecretKey).Should().BeTrue();
        PluginConfigProtocol.IsSecret("Scrinia:Embeddings:VoyageAiApiKey").Should().BeTrue();
        PluginConfigProtocol.IsSecret("Scrinia:Embeddings:Provider").Should().BeFalse();
        PluginConfigProtocol.IsSecret("Scrinia:Embeddings:OllamaBaseUrl").Should().BeFalse();
    }

    [Fact]
    public void EnvVarName_IsDeterministicAndSanitized()
    {
        PluginConfigProtocol.EnvVarName(SecretKey)
            .Should().Be("SCRINIA_PLUGIN_CFG__SCRINIA_EMBEDDINGS_OPENAIAPIKEY");
    }

    [Fact]
    public void BuildArguments_OmitsSecretsButKeepsNonSecrets()
    {
        var args = McpPluginHost.BuildArguments("/data", "/models", Config());

        // Non-secret config is still present on the command line.
        args.Should().ContainInConsecutiveOrder("--config", "Scrinia:Embeddings:Provider=openai");
        // The secret value and its config pair never appear in argv.
        args.Should().NotContain(a => a.Contains(SecretVal));
        args.Should().NotContain(a => a.Contains(SecretKey));
    }

    [Fact]
    public void BuildSecretEnvironment_CarriesSecretUnderMappedName()
    {
        var env = McpPluginHost.BuildSecretEnvironment(Config());

        env.Should().ContainKey(PluginConfigProtocol.EnvVarName(SecretKey))
            .WhoseValue.Should().Be(SecretVal);
        // Non-secret keys are not placed in the environment.
        env.Should().NotContainKey(PluginConfigProtocol.EnvVarName("Scrinia:Embeddings:Provider"));
    }

    [Theory]
    [InlineData("Scrinia:Embeddings:AzureEndpoint")]
    [InlineData("Scrinia:Embeddings:AzureApiKey")]
    [InlineData("Scrinia:Embeddings:GoogleBaseUrl")]
    [InlineData("Scrinia:Embeddings:GoogleApiKey")]
    [InlineData("Scrinia:Embeddings:VoyageAiBaseUrl")]
    [InlineData("Scrinia:Embeddings:VoyageAiApiKey")]
    [InlineData("Scrinia:Embeddings:FutureOption")]
    public void UnlistedKeys_AreNotForwarded(string key)
    {
        const string value = "unlisted-value-canary";
        string? Resolve(string candidate) => candidate == key ? value : null;

        McpPluginHost.BuildArguments("/data", "/models", Resolve)
            .Should().NotContain(arg => arg.Contains(key) || arg.Contains(value));
        McpPluginHost.BuildSecretEnvironment(Resolve).Should().BeEmpty();
    }

    [Fact]
    public void BuildOptions_ReadsOnlyAllowlistedKeys()
    {
        string? Resolve(string key) => PluginConfigProtocol.Keys.Contains(key, StringComparer.OrdinalIgnoreCase)
            ? Config()(key)
            : throw new InvalidOperationException($"Unexpected configuration key {key}.");

        var options = PluginConfigProtocol.BuildOptions(Resolve);

        options.Provider.Should().Be("openai");
        options.OpenAiApiKey.Should().Be(SecretVal);
    }

    [Fact]
    public void BuildOptions_OmitsRawValuesFromDiagnostics()
    {
        const string malformed = "malformed-integer-canary";
        var warnings = new List<string>();
        var options = PluginConfigProtocol.BuildOptions(key => key switch
        {
            SecretKey => SecretVal,
            "Scrinia:Embeddings:ChunkSize" => malformed,
            _ => null,
        }, warnings.Add);

        options.OpenAiApiKey.Should().Be(SecretVal);
        warnings.Should().ContainSingle().Which.Should()
            .Contain("Scrinia:Embeddings:ChunkSize").And.Contain("InvalidFormat").And.Contain("Integer");
        warnings.Should().NotContain(warning => warning.Contains(SecretVal) || warning.Contains(malformed));
    }

    [Fact]
    public void BuildOptions_PreservesAnExplicitEmptyString()
    {
        var options = PluginConfigProtocol.BuildOptions(key => key == SecretKey ? "" : null);

        options.OpenAiApiKey.Should().BeEmpty();
    }

    [Fact]
    public void ApplySecretEnvironment_RoundTripsFromBuiltEnvironment()
    {
        var env = McpPluginHost.BuildSecretEnvironment(Config());
        var configValues = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        PluginConfigProtocol.ApplySecretEnvironment(
            configValues, name => env.TryGetValue(name, out var v) ? v : null);

        configValues.Should().ContainKey(SecretKey).WhoseValue.Should().Be(SecretVal);
    }
}
