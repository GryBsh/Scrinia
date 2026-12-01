using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Resilience;

namespace Scrinia.Tests.Embeddings;

public sealed class EmbeddingOptionsReaderTests
{
    private const string Prefix = "Scrinia:Embeddings:";

    [Fact]
    public void Reader_CoversEveryWritablePropertyExactlyOnce()
    {
        var settings = new Dictionary<string, (string Input, object Expected)>
        {
            [nameof(EmbeddingOptions.Provider)] = ("azure", "azure"),
            [nameof(EmbeddingOptions.SemanticWeight)] = ("12.5", 12.5),
            [nameof(EmbeddingOptions.OllamaBaseUrl)] = ("http://ollama.example", "http://ollama.example"),
            [nameof(EmbeddingOptions.OllamaModel)] = ("ollama-model", "ollama-model"),
            [nameof(EmbeddingOptions.OpenAiApiKey)] = ("openai-test-key", "openai-test-key"),
            [nameof(EmbeddingOptions.OpenAiModel)] = ("openai-model", "openai-model"),
            [nameof(EmbeddingOptions.OpenAiBaseUrl)] = ("https://openai.example", "https://openai.example"),
            [nameof(EmbeddingOptions.VoyageAiApiKey)] = ("voyage-test-key", "voyage-test-key"),
            [nameof(EmbeddingOptions.VoyageAiModel)] = ("voyage-model", "voyage-model"),
            [nameof(EmbeddingOptions.VoyageAiBaseUrl)] = ("https://voyage.example", "https://voyage.example"),
            [nameof(EmbeddingOptions.AzureEndpoint)] = ("https://azure.example", "https://azure.example"),
            [nameof(EmbeddingOptions.AzureApiKey)] = ("azure-test-key", "azure-test-key"),
            [nameof(EmbeddingOptions.AzureDeployment)] = ("azure-deployment", "azure-deployment"),
            [nameof(EmbeddingOptions.AzureModel)] = ("azure-model", "azure-model"),
            [nameof(EmbeddingOptions.AzureApiVersion)] = ("2025-01-01", "2025-01-01"),
            [nameof(EmbeddingOptions.AzureUseV1)] = ("true", true),
            [nameof(EmbeddingOptions.GoogleApiKey)] = ("google-test-key", "google-test-key"),
            [nameof(EmbeddingOptions.GoogleModel)] = ("google-model", "google-model"),
            [nameof(EmbeddingOptions.GoogleBaseUrl)] = ("https://google.example", "https://google.example"),
            [nameof(EmbeddingOptions.GoogleDimensions)] = ("256", 256),
            [nameof(EmbeddingOptions.MaxRetries)] = ("7", 7),
            [nameof(EmbeddingOptions.RetryBaseDelayMs)] = ("345", 345),
            [nameof(EmbeddingOptions.CircuitBreakerThreshold)] = ("9", 9),
            [nameof(EmbeddingOptions.CircuitBreakerCooldownSeconds)] = ("71", 71),
            [nameof(EmbeddingOptions.ChunkSize)] = ("840", 840),
            [nameof(EmbeddingOptions.ChunkOverlap)] = ("42", 42),
            [nameof(EmbeddingOptions.MaxChunksPerMemory)] = ("270", 270),
        };
        var properties = WritableProperties();
        var propertyNames = properties.Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(propertyNames, EmbeddingOptionsReader.SupportedPropertyNames.Order(StringComparer.Ordinal));
        Assert.Equal(propertyNames, settings.Keys.Order(StringComparer.Ordinal));

        var values = settings.ToDictionary(setting => Prefix + setting.Key, setting => setting.Value.Input);
        var requestedKeys = new List<string>();
        var result = EmbeddingOptionsReader.Read(key =>
        {
            requestedKeys.Add(key);
            return values[key];
        });

        Assert.Equal(values.Keys.Order(StringComparer.Ordinal), requestedKeys.Order(StringComparer.Ordinal));
        foreach (var property in properties)
            Assert.Equal(settings[property.Name].Expected, property.GetValue(result.Options));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void MalformedField_PreservesValidSiblings()
    {
        var result = Read(
            (nameof(EmbeddingOptions.SemanticWeight), "secret-canary"),
            (nameof(EmbeddingOptions.ChunkSize), "400"),
            (nameof(EmbeddingOptions.ChunkOverlap), "40"));

        Assert.Equal(new EmbeddingOptions().SemanticWeight, result.Options.SemanticWeight);
        Assert.Equal(400, result.Options.ChunkSize);
        Assert.Equal(40, result.Options.ChunkOverlap);
        Assert.Equal(
            new EmbeddingConfigurationDiagnostic(
                Prefix + nameof(EmbeddingOptions.SemanticWeight),
                EmbeddingConfigurationDiagnosticCode.InvalidFormat,
                EmbeddingConfigurationValueKind.Number),
            Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void MissingValues_PreserveAllDefaults()
    {
        var result = EmbeddingOptionsReader.Read(_ => null);
        var defaults = new EmbeddingOptions();

        foreach (var property in WritableProperties())
            Assert.Equal(property.GetValue(defaults), property.GetValue(result.Options));
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void EmptyStrings_PreserveExplicitValues()
    {
        var properties = WritableProperties().Where(property => property.PropertyType == typeof(string)).ToArray();
        var settings = properties.Select(property => (property.Name, "")).ToArray();

        var result = Read(settings);

        foreach (var property in properties)
            Assert.Equal("", property.GetValue(result.Options));
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("yes", "12.5")]
    public void InvalidBooleanAndInteger_PreserveTheirOwnDefaults(string useV1Text, string dimensionsText)
    {
        var result = Read(
            (nameof(EmbeddingOptions.AzureUseV1), useV1Text),
            (nameof(EmbeddingOptions.GoogleDimensions), dimensionsText),
            (nameof(EmbeddingOptions.GoogleModel), "configured-google-model"));

        Assert.Equal(new EmbeddingOptions().AzureUseV1, result.Options.AzureUseV1);
        Assert.Equal(new EmbeddingOptions().GoogleDimensions, result.Options.GoogleDimensions);
        Assert.Equal("configured-google-model", result.Options.GoogleModel);
        Assert.Equal(
            new[]
            {
                new EmbeddingConfigurationDiagnostic(
                    Prefix + nameof(EmbeddingOptions.AzureUseV1),
                    EmbeddingConfigurationDiagnosticCode.InvalidFormat,
                    EmbeddingConfigurationValueKind.Boolean),
                new EmbeddingConfigurationDiagnostic(
                    Prefix + nameof(EmbeddingOptions.GoogleDimensions),
                    EmbeddingConfigurationDiagnosticCode.InvalidFormat,
                    EmbeddingConfigurationValueKind.Integer),
            },
            result.Diagnostics.OrderBy(diagnostic => diagnostic.Key, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("en-US")]
    public void SemanticWeight_UsesInvariantFloatSyntax(string culture)
    {
        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var valid = Read((nameof(EmbeddingOptions.SemanticWeight), "12.5"));
            var invalid = Read((nameof(EmbeddingOptions.SemanticWeight), "1,5"));

            Assert.Equal(12.5, valid.Options.SemanticWeight);
            Assert.Empty(valid.Diagnostics);
            Assert.Equal(new EmbeddingOptions().SemanticWeight, invalid.Options.SemanticWeight);
            Assert.Equal(EmbeddingConfigurationDiagnosticCode.InvalidFormat, Assert.Single(invalid.Diagnostics).Code);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("-12.5", -12.5)]
    [InlineData("NaN", double.NaN)]
    [InlineData("Infinity", double.PositiveInfinity)]
    [InlineData("-Infinity", double.NegativeInfinity)]
    [InlineData("1e9999", double.PositiveInfinity)]
    public void SemanticWeight_AcceptsTheEstablishedFloatValues(string input, double expected)
    {
        var result = Read((nameof(EmbeddingOptions.SemanticWeight), input));

        Assert.Equal(expected, result.Options.SemanticWeight);
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("0", "-1", "0")]
    [InlineData("-1", "-2", "-3")]
    public void InvalidChunkBounds_RestoreDefaults(string size, string overlap, string cap)
    {
        var result = Read(
            (nameof(EmbeddingOptions.ChunkSize), size),
            (nameof(EmbeddingOptions.ChunkOverlap), overlap),
            (nameof(EmbeddingOptions.MaxChunksPerMemory), cap));
        var defaults = new EmbeddingOptions();

        Assert.Equal(defaults.ChunkSize, result.Options.ChunkSize);
        Assert.Equal(defaults.ChunkOverlap, result.Options.ChunkOverlap);
        Assert.Equal(defaults.MaxChunksPerMemory, result.Options.MaxChunksPerMemory);
        AssertIntegerDiagnostics(
            result,
            EmbeddingConfigurationDiagnosticCode.OutOfRange,
            nameof(EmbeddingOptions.ChunkOverlap),
            nameof(EmbeddingOptions.ChunkSize),
            nameof(EmbeddingOptions.MaxChunksPerMemory));
    }

    [Theory]
    [InlineData("400", "400")]
    [InlineData("400", "401")]
    public void OverlapAtOrAboveSize_RestoresBothDefaults(string size, string overlap)
    {
        var result = Read(
            (nameof(EmbeddingOptions.ChunkSize), size),
            (nameof(EmbeddingOptions.ChunkOverlap), overlap),
            (nameof(EmbeddingOptions.MaxChunksPerMemory), "207"));
        var defaults = new EmbeddingOptions();

        Assert.Equal(defaults.ChunkSize, result.Options.ChunkSize);
        Assert.Equal(defaults.ChunkOverlap, result.Options.ChunkOverlap);
        Assert.Equal(207, result.Options.MaxChunksPerMemory);
        AssertIntegerDiagnostics(
            result,
            EmbeddingConfigurationDiagnosticCode.Normalized,
            nameof(EmbeddingOptions.ChunkOverlap),
            nameof(EmbeddingOptions.ChunkSize));
    }

    [Theory]
    [InlineData("1000")]
    [InlineData("1250")]
    public void ChunkCapAtOrAboveStride_ClampsTo999(string cap)
    {
        var result = Read((nameof(EmbeddingOptions.MaxChunksPerMemory), cap));

        Assert.Equal(999, result.Options.MaxChunksPerMemory);
        AssertIntegerDiagnostics(
            result, EmbeddingConfigurationDiagnosticCode.Normalized, nameof(EmbeddingOptions.MaxChunksPerMemory));
    }

    [Theory]
    [InlineData("-1", "0", 0, 1)]
    [InlineData("11", "10001", 10, 10000)]
    public void RetryBounds_MatchRetryOptions(string retries, string delay, int expectedRetries, int expectedDelay)
    {
        var result = Read(
            (nameof(EmbeddingOptions.MaxRetries), retries),
            (nameof(EmbeddingOptions.RetryBaseDelayMs), delay));
        var retryOptions = new RetryOptions(
            int.Parse(retries, CultureInfo.InvariantCulture), int.Parse(delay, CultureInfo.InvariantCulture));

        Assert.Equal(expectedRetries, result.Options.MaxRetries);
        Assert.Equal(expectedDelay, result.Options.RetryBaseDelayMs);
        Assert.Equal(retryOptions.MaxRetries, result.Options.MaxRetries);
        Assert.Equal(retryOptions.BaseDelayMs, result.Options.RetryBaseDelayMs);
        AssertIntegerDiagnostics(
            result,
            EmbeddingConfigurationDiagnosticCode.Normalized,
            nameof(EmbeddingOptions.MaxRetries),
            nameof(EmbeddingOptions.RetryBaseDelayMs));
    }

    [Theory]
    [InlineData(nameof(EmbeddingOptions.CircuitBreakerThreshold), "0")]
    [InlineData(nameof(EmbeddingOptions.CircuitBreakerThreshold), "-1")]
    [InlineData(nameof(EmbeddingOptions.CircuitBreakerCooldownSeconds), "-1")]
    [InlineData(nameof(EmbeddingOptions.GoogleDimensions), "-1")]
    public void InvalidBreakerAndDimensionBounds_DefaultOnlyTheAffectedField(string invalidProperty, string value)
    {
        var validSettings = new Dictionary<string, int>
        {
            [nameof(EmbeddingOptions.CircuitBreakerThreshold)] = 8,
            [nameof(EmbeddingOptions.CircuitBreakerCooldownSeconds)] = 19,
            [nameof(EmbeddingOptions.GoogleDimensions)] = 256,
        };
        var settings = validSettings.Select(setting =>
            (setting.Key, setting.Key == invalidProperty ? value : setting.Value.ToString(CultureInfo.InvariantCulture)));

        var result = Read(settings.ToArray());
        var defaults = new EmbeddingOptions();

        foreach (var property in WritableProperties().Where(property => validSettings.ContainsKey(property.Name)))
        {
            object? expected = property.Name == invalidProperty ? property.GetValue(defaults) : validSettings[property.Name];
            Assert.Equal(expected, property.GetValue(result.Options));
        }
        AssertIntegerDiagnostics(result, EmbeddingConfigurationDiagnosticCode.OutOfRange, invalidProperty);
    }

    [Fact]
    public void ZeroCooldownAndDimensions_AreValid()
    {
        var result = Read(
            (nameof(EmbeddingOptions.CircuitBreakerCooldownSeconds), "0"),
            (nameof(EmbeddingOptions.GoogleDimensions), "0"));

        Assert.Equal(0, result.Options.CircuitBreakerCooldownSeconds);
        Assert.Equal(0, result.Options.GoogleDimensions);
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData("2147483648")]
    [InlineData("-2147483649")]
    public void IntegerOverflow_DefaultsOnlyTheAffectedField(string value)
    {
        var result = Read(
            (nameof(EmbeddingOptions.RetryBaseDelayMs), value),
            (nameof(EmbeddingOptions.MaxRetries), "4"));

        Assert.Equal(new EmbeddingOptions().RetryBaseDelayMs, result.Options.RetryBaseDelayMs);
        Assert.Equal(4, result.Options.MaxRetries);
        AssertIntegerDiagnostics(
            result, EmbeddingConfigurationDiagnosticCode.InvalidFormat, nameof(EmbeddingOptions.RetryBaseDelayMs));
    }

    [Fact]
    public void Diagnostics_DisplayAndSerializeOnlySafeMetadata()
    {
        const string invalidWeight = "secret-canary";
        const string requestedCap = "834671";
        const string credential = "azure-credential-canary";
        var result = Read(
            (nameof(EmbeddingOptions.SemanticWeight), invalidWeight),
            (nameof(EmbeddingOptions.MaxChunksPerMemory), requestedCap),
            (nameof(EmbeddingOptions.AzureApiKey), credential));

        Assert.Equal(credential, result.Options.AzureApiKey);
        Assert.Equal(2, result.Diagnostics.Count);
        string displayed = string.Join(Environment.NewLine, result.Diagnostics);
        string serialized = JsonSerializer.Serialize(result.Diagnostics);
        foreach (string text in new[] { displayed, serialized })
        {
            Assert.Contains(Prefix + nameof(EmbeddingOptions.SemanticWeight), text);
            Assert.Contains(Prefix + nameof(EmbeddingOptions.MaxChunksPerMemory), text);
            Assert.DoesNotContain(invalidWeight, text);
            Assert.DoesNotContain(requestedCap, text);
            Assert.DoesNotContain(credential, text);
            Assert.DoesNotContain("Options", text);
        }

        string[] safeProperties = ["Code", "ExpectedType", "Key"];
        using var document = JsonDocument.Parse(serialized);
        foreach (var diagnostic in document.RootElement.EnumerateArray())
        {
            Assert.Equal(
                safeProperties,
                diagnostic.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        }
    }

    private static void AssertIntegerDiagnostics(
        EmbeddingOptionsReadResult result, EmbeddingConfigurationDiagnosticCode code, params string[] propertyNames)
    {
        var expected = propertyNames.Order(StringComparer.Ordinal).Select(name =>
            new EmbeddingConfigurationDiagnostic(Prefix + name, code, EmbeddingConfigurationValueKind.Integer));
        Assert.Equal(expected, result.Diagnostics.OrderBy(diagnostic => diagnostic.Key, StringComparer.Ordinal));
    }

    private static PropertyInfo[] WritableProperties() =>
        typeof(EmbeddingOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(property => property.SetMethod?.IsPublic == true)
            .ToArray();

    private static EmbeddingOptionsReadResult Read(params (string PropertyName, string Value)[] settings)
    {
        var values = settings.ToDictionary(setting => Prefix + setting.PropertyName, setting => setting.Value);
        return EmbeddingOptionsReader.Read(key => values.GetValueOrDefault(key));
    }
}
