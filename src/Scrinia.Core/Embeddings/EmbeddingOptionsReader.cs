using System.Globalization;
using Scrinia.Core.Resilience;
using static Scrinia.Core.Embeddings.EmbeddingConfigurationDiagnosticCode;

namespace Scrinia.Core.Embeddings;

internal sealed record EmbeddingOptionsReadResult(
    EmbeddingOptions Options,
    IReadOnlyList<EmbeddingConfigurationDiagnostic> Diagnostics);

internal static class EmbeddingOptionsReader
{
    private const string KeyPrefix = "Scrinia:Embeddings:";

    private static readonly OptionDescriptor[] Fields =
    [
        StringField(nameof(EmbeddingOptions.Provider), static (options, value) => options.Provider = value),
        ParsedField<double>(nameof(EmbeddingOptions.SemanticWeight), EmbeddingConfigurationValueKind.Number,
            static (string text, out double value) =>
                double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            static (options, value) => options.SemanticWeight = value),
        StringField(nameof(EmbeddingOptions.OllamaBaseUrl), static (options, value) => options.OllamaBaseUrl = value),
        StringField(nameof(EmbeddingOptions.OllamaModel), static (options, value) => options.OllamaModel = value),
        StringField(nameof(EmbeddingOptions.OpenAiApiKey), static (options, value) => options.OpenAiApiKey = value),
        StringField(nameof(EmbeddingOptions.OpenAiModel), static (options, value) => options.OpenAiModel = value),
        StringField(nameof(EmbeddingOptions.OpenAiBaseUrl), static (options, value) => options.OpenAiBaseUrl = value),
        StringField(nameof(EmbeddingOptions.VoyageAiApiKey), static (options, value) => options.VoyageAiApiKey = value),
        StringField(nameof(EmbeddingOptions.VoyageAiModel), static (options, value) => options.VoyageAiModel = value),
        StringField(nameof(EmbeddingOptions.VoyageAiBaseUrl), static (options, value) => options.VoyageAiBaseUrl = value),
        StringField(nameof(EmbeddingOptions.AzureEndpoint), static (options, value) => options.AzureEndpoint = value),
        StringField(nameof(EmbeddingOptions.AzureApiKey), static (options, value) => options.AzureApiKey = value),
        StringField(nameof(EmbeddingOptions.AzureDeployment), static (options, value) => options.AzureDeployment = value),
        StringField(nameof(EmbeddingOptions.AzureModel), static (options, value) => options.AzureModel = value),
        StringField(nameof(EmbeddingOptions.AzureApiVersion), static (options, value) => options.AzureApiVersion = value),
        ParsedField<bool>(nameof(EmbeddingOptions.AzureUseV1), EmbeddingConfigurationValueKind.Boolean,
            bool.TryParse, static (options, value) => options.AzureUseV1 = value),
        StringField(nameof(EmbeddingOptions.GoogleApiKey), static (options, value) => options.GoogleApiKey = value),
        StringField(nameof(EmbeddingOptions.GoogleModel), static (options, value) => options.GoogleModel = value),
        StringField(nameof(EmbeddingOptions.GoogleBaseUrl), static (options, value) => options.GoogleBaseUrl = value),
        IntegerField(nameof(EmbeddingOptions.GoogleDimensions),
            static (options, value) => options.GoogleDimensions = value, static value => value >= 0),
        IntegerField(nameof(EmbeddingOptions.MaxRetries), static (options, value) => options.MaxRetries = value),
        IntegerField(nameof(EmbeddingOptions.RetryBaseDelayMs), static (options, value) => options.RetryBaseDelayMs = value),
        IntegerField(nameof(EmbeddingOptions.CircuitBreakerThreshold),
            static (options, value) => options.CircuitBreakerThreshold = value, static value => value > 0),
        IntegerField(nameof(EmbeddingOptions.CircuitBreakerCooldownSeconds),
            static (options, value) => options.CircuitBreakerCooldownSeconds = value, static value => value >= 0),
        IntegerField(nameof(EmbeddingOptions.ChunkSize),
            static (options, value) => options.ChunkSize = value, static value => value > 0),
        IntegerField(nameof(EmbeddingOptions.ChunkOverlap),
            static (options, value) => options.ChunkOverlap = value, static value => value >= 0),
        IntegerField(nameof(EmbeddingOptions.MaxChunksPerMemory),
            static (options, value) => options.MaxChunksPerMemory = value),
    ];

    internal static IReadOnlyList<string> SupportedPropertyNames { get; } =
        Array.AsReadOnly(Fields.Select(field => field.PropertyName).ToArray());

    internal static EmbeddingOptionsReadResult Read(Func<string, string?> resolve)
    {
        ArgumentNullException.ThrowIfNull(resolve);

        var values = new string?[Fields.Length];
        for (int i = 0; i < Fields.Length; i++)
            values[i] = resolve(Fields[i].Key);

        var options = new EmbeddingOptions();
        var diagnostics = new List<EmbeddingConfigurationDiagnostic>();
        for (int i = 0; i < Fields.Length; i++)
        {
            var field = Fields[i];
            if (values[i] is { } value && field.Assign(options, value) is { } code)
                diagnostics.Add(new(field.Key, code, field.ExpectedType));
        }

        ApplyGuardrails(options, diagnostics);
        return new(options, diagnostics.AsReadOnly());
    }

    private static void ApplyGuardrails(EmbeddingOptions options, List<EmbeddingConfigurationDiagnostic> diagnostics)
    {
        var retry = new RetryOptions(options.MaxRetries, options.RetryBaseDelayMs);
        ReportCorrection(nameof(EmbeddingOptions.MaxRetries), options.MaxRetries, retry.MaxRetries);
        ReportCorrection(nameof(EmbeddingOptions.RetryBaseDelayMs), options.RetryBaseDelayMs, retry.BaseDelayMs);
        options.MaxRetries = retry.MaxRetries;
        options.RetryBaseDelayMs = retry.BaseDelayMs;

        int size = options.ChunkSize;
        int overlap = options.ChunkOverlap;
        int cap = options.MaxChunksPerMemory;

        // The shared guardrails also produce human-readable messages containing input values.
        // Compare the corrected fields to generate diagnostics that carry only metadata.
        options.NormalizeGuardrails();

        ReportCorrection(nameof(EmbeddingOptions.ChunkSize), size, options.ChunkSize);
        ReportCorrection(nameof(EmbeddingOptions.ChunkOverlap), overlap, options.ChunkOverlap);
        ReportCorrection(nameof(EmbeddingOptions.MaxChunksPerMemory), cap, options.MaxChunksPerMemory,
            cap > EmbeddingOptions.MaxChunksPerMemoryCeiling ? Normalized : OutOfRange);

        void ReportCorrection(string propertyName, int original, int corrected,
            EmbeddingConfigurationDiagnosticCode code = Normalized)
        {
            if (original != corrected)
                diagnostics.Add(new(KeyPrefix + propertyName, code, EmbeddingConfigurationValueKind.Integer));
        }
    }

    private static OptionDescriptor StringField(string propertyName, Action<EmbeddingOptions, string> assign) =>
        new(propertyName, EmbeddingConfigurationValueKind.String, (options, text) =>
        {
            assign(options, text);
            return null;
        });

    private static OptionDescriptor IntegerField(
        string propertyName, Action<EmbeddingOptions, int> assign, Func<int, bool>? isValid = null) =>
        ParsedField<int>(propertyName, EmbeddingConfigurationValueKind.Integer,
            static (string text, out int value) =>
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            assign, isValid);

    private static OptionDescriptor ParsedField<T>(
        string propertyName,
        EmbeddingConfigurationValueKind expectedType,
        TryParseOption<T> tryParse,
        Action<EmbeddingOptions, T> assign,
        Func<T, bool>? isValid = null) =>
        new(propertyName, expectedType, (options, text) =>
        {
            if (!tryParse(text, out var value))
                return InvalidFormat;
            if (isValid is not null && !isValid(value))
                return OutOfRange;

            assign(options, value);
            return null;
        });

    private delegate bool TryParseOption<T>(string text, out T value);

    private sealed record OptionDescriptor(
        string PropertyName,
        EmbeddingConfigurationValueKind ExpectedType,
        Func<EmbeddingOptions, string, EmbeddingConfigurationDiagnosticCode?> Assign)
    {
        public string Key { get; } = KeyPrefix + PropertyName;
    }
}
