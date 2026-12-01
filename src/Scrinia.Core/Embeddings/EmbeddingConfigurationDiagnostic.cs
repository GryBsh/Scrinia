namespace Scrinia.Core.Embeddings;

internal sealed record EmbeddingConfigurationDiagnostic(
    string Key,
    EmbeddingConfigurationDiagnosticCode Code,
    EmbeddingConfigurationValueKind ExpectedType);

internal enum EmbeddingConfigurationDiagnosticCode
{
    InvalidFormat,
    OutOfRange,
    Normalized,
}

internal enum EmbeddingConfigurationValueKind
{
    String,
    Integer,
    Number,
    Boolean,
}
