using Microsoft.Extensions.Logging;
using Scrinia.Core.Embeddings.Providers;
using Scrinia.Core.Resilience;

namespace Scrinia.Core.Embeddings;

/// <summary>Creates the appropriate <see cref="IEmbeddingProvider"/> from configuration.</summary>
public static class EmbeddingProviderFactory
{
    public static IEmbeddingProvider Create(EmbeddingOptions options, string modelsDir, ILogger logger) =>
        Create(options, modelsDir, logger, registerBreaker: true);

    internal static IEmbeddingProvider CreateUnregistered(EmbeddingOptions options, string modelsDir, ILogger logger) =>
        Create(options, modelsDir, logger, registerBreaker: false);

    private static IEmbeddingProvider Create(EmbeddingOptions options, string modelsDir, ILogger logger, bool registerBreaker)
    {
        try
        {
            var retryOptions = new RetryOptions(options.MaxRetries, options.RetryBaseDelayMs);
            var cbOptions = new CircuitBreakerOptions(options.CircuitBreakerThreshold, options.CircuitBreakerCooldownSeconds);

            var provider = options.Provider.ToLowerInvariant();
            CircuitBreaker CreateBreaker()
            {
                var breaker = new CircuitBreaker(cbOptions);
                if (registerBreaker) CircuitBreakerRegistry.Register($"embedding:{provider}", breaker);
                return breaker;
            }

            switch (provider)
            {
                case "model2vec":
                    return CreateModel2Vec(modelsDir, logger);
                case "ollama":
                    return new OllamaEmbeddingProvider(options.OllamaBaseUrl, options.OllamaModel, logger, CreateBreaker(), retryOptions);
                case "openai":
                    return new OpenAiEmbeddingProvider(options.OpenAiApiKey, options.OpenAiModel, options.OpenAiBaseUrl, logger, CreateBreaker(), retryOptions);
                case "voyageai":
                    return new VoyageAiEmbeddingProvider(options.VoyageAiApiKey, options.VoyageAiModel, options.VoyageAiBaseUrl, logger, CreateBreaker(), retryOptions);
                case "azure":
                    return new AzureAiEmbeddingProvider(options.AzureEndpoint, options.AzureApiKey, options.AzureDeployment, options.AzureModel, options.AzureApiVersion, options.AzureUseV1, logger, CreateBreaker(), retryOptions);
                case "google":
                    return new GoogleGeminiEmbeddingProvider(options.GoogleApiKey, options.GoogleModel, options.GoogleBaseUrl, options.GoogleDimensions, logger, CreateBreaker(), retryOptions);
                case "none":
                case "":
                    return new NullEmbeddingProvider();
                default:
                    logger.LogWarning("Unrecognized embedding provider. Using lexical search.");
                    return new NullEmbeddingProvider();
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Embedding provider initialization failed ({ErrorType}). Using lexical search.", ex.GetType().Name);
            return new NullEmbeddingProvider();
        }
    }

    private static IEmbeddingProvider CreateModel2Vec(string modelsDir, ILogger logger)
    {
        string modelDir = Path.Combine(modelsDir, "m2v-MiniLM-L6-v2");
        if (!Model2VecModelManager.IsModelAvailable(modelDir))
        {
            logger.LogWarning("Model2Vec model not downloaded. Run 'scri setup' to download it.");
            return new NullEmbeddingProvider();
        }
        return Model2VecProvider.Load(modelDir, logger);
    }
}
