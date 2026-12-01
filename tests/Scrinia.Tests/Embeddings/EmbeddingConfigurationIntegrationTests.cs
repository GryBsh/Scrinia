using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Scrinia.Commands;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Embeddings.Providers;
using Scrinia.Core.Resilience;
using WorkspaceConfig = Scrinia.Core.Configuration.WorkspaceConfig;

namespace Scrinia.Tests.Embeddings;

[Collection(EnvVarConventionCollection.Name)]
public sealed class EmbeddingConfigurationIntegrationTests
{
    private const string Prefix = "Scrinia:Embeddings:";

    [Fact]
    public void AzureWorkspaceSettings_CreateTheConfiguredProvider()
    {
        using var store = new TestHelpers.StoreScope();
        var options = ReadWorkspaceOptions(store.WorkspaceDir,
            ("Provider", "azure"),
            ("AzureEndpoint", "https://azure.example.invalid/"),
            ("AzureApiKey", "azure-test-key"),
            ("AzureDeployment", "test-deployment"),
            ("AzureModel", "test-azure-model"),
            ("AzureApiVersion", "2024-11-01"),
            ("AzureUseV1", "true"));
        using var provider = CreateProvider(options, store.WorkspaceDir);

        var azure = Assert.IsType<AzureAiEmbeddingProvider>(provider);
        Assert.Equal("azure:test-azure-model", azure.Signature);
        Assert.Equal("azure", options.Provider);
        Assert.Equal("https://azure.example.invalid/", options.AzureEndpoint);
        Assert.Equal("azure-test-key", options.AzureApiKey);
        Assert.Equal("test-deployment", options.AzureDeployment);
        Assert.Equal("test-azure-model", options.AzureModel);
        Assert.Equal("2024-11-01", options.AzureApiVersion);
        Assert.True(options.AzureUseV1);
    }

    [Fact]
    public void GoogleWorkspaceSettings_CreateTheConfiguredProvider()
    {
        using var store = new TestHelpers.StoreScope();
        var options = ReadWorkspaceOptions(store.WorkspaceDir,
            ("Provider", "google"),
            ("GoogleApiKey", "google-test-key"),
            ("GoogleModel", "test-google-model"),
            ("GoogleBaseUrl", "https://google.example.invalid/"),
            ("GoogleDimensions", "384"));
        using var provider = CreateProvider(options, store.WorkspaceDir);

        var google = Assert.IsType<GoogleGeminiEmbeddingProvider>(provider);
        Assert.Equal("google:test-google-model", google.Signature);
        Assert.Equal(384, google.Dimensions);
        Assert.Equal("google", options.Provider);
        Assert.Equal("google-test-key", options.GoogleApiKey);
        Assert.Equal("test-google-model", options.GoogleModel);
        Assert.Equal("https://google.example.invalid/", options.GoogleBaseUrl);
        Assert.Equal(384, options.GoogleDimensions);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 3)]
    public async Task ConfiguredMaxRetries_DeterminesAttemptsAgainstA503Response(int retries, int expectedAttempts)
    {
        using var store = new TestHelpers.StoreScope();
        await using var endpoint = new UnavailableEmbeddingEndpoint();
        var options = ReadWorkspaceOptions(store.WorkspaceDir,
            ("Provider", "openai"),
            ("OpenAiApiKey", "test-key"),
            ("OpenAiBaseUrl", endpoint.Url),
            ("MaxRetries", retries.ToString(CultureInfo.InvariantCulture)),
            ("RetryBaseDelayMs", "1"));
        Assert.Equal(endpoint.Url, options.OpenAiBaseUrl);
        var previousProxy = HttpClient.DefaultProxy;
        try
        {
            // Keep this request on loopback even when the runner configures an HTTP proxy.
            HttpClient.DefaultProxy = new WebProxy();
            using var provider = CreateProvider(options, store.WorkspaceDir);
            Assert.IsType<OpenAiEmbeddingProvider>(provider);

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            Assert.Null(await provider.EmbedAsync("retry-test", timeout.Token));
        }
        finally
        {
            HttpClient.DefaultProxy = previousProxy;
        }

        Assert.Equal(expectedAttempts, endpoint.RequestCount);
        Assert.Equal(retries, options.MaxRetries);
        Assert.Equal(1, options.RetryBaseDelayMs);
    }

    [Fact]
    public void HostDiagnostics_OmitSecretAndMalformedValue()
    {
        using var store = new TestHelpers.StoreScope();
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        var previous = Console.Error;

        Console.SetError(stderr);
        try
        {
            ReadWorkspaceOptions(store.WorkspaceDir,
                ("OpenAiApiKey", "host-secret-canary"),
                ("SemanticWeight", "host-malformed-canary"));
        }
        finally
        {
            Console.SetError(previous);
        }

        var warning = stderr.ToString();
        Assert.Contains("Scrinia:Embeddings:SemanticWeight", warning, StringComparison.Ordinal);
        Assert.Contains("InvalidFormat", warning, StringComparison.Ordinal);
        Assert.Contains("Number", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("host-secret-canary", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("host-malformed-canary", warning, StringComparison.Ordinal);
    }

    private static EmbeddingOptions ReadWorkspaceOptions(string root, params (string Key, string Value)[] settings)
    {
        WorkspaceConfig.Save(root, settings.ToDictionary(setting => Prefix + setting.Key, setting => setting.Value));
        var priorEnvironment = new Dictionary<string, string?>();
        WorkspaceSetup.OverrideRoot(root);
        try
        {
            foreach (var (key, _) in settings)
            {
                string configKey = (Prefix + key).ToUpperInvariant();
                foreach (string variable in new[] { configKey.Replace(':', '_'), configKey.Replace(":", "__") })
                {
                    priorEnvironment.Add(variable, Environment.GetEnvironmentVariable(variable));
                    Environment.SetEnvironmentVariable(variable, null);
                }
            }

            return EmbeddingsHost.BuildEmbeddingOptions();
        }
        finally
        {
            WorkspaceSetup.OverrideRoot(null);
            foreach (var (variable, priorValue) in priorEnvironment)
                Environment.SetEnvironmentVariable(variable, priorValue);
        }
    }

    private static IEmbeddingProvider CreateProvider(EmbeddingOptions options, string workspaceRoot)
    {
        string registryKey = $"embedding:{options.Provider}";
        CircuitBreakerRegistry.TryGet(registryKey, out var previous);
        try
        {
            return EmbeddingProviderFactory.Create(options, Path.Combine(workspaceRoot, "models"), NullLogger.Instance);
        }
        finally
        {
            if (previous is null)
                CircuitBreakerRegistry.Remove(registryKey);
            else
                CircuitBreakerRegistry.Register(registryKey, previous);
        }
    }

    private sealed class UnavailableEmbeddingEndpoint : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _serve;
        private int _requestCount;

        internal UnavailableEmbeddingEndpoint()
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/v1";
            _serve = ServeAsync();
        }

        internal string Url { get; }
        internal int RequestCount => Volatile.Read(ref _requestCount);

        private async Task ServeAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                var ct = _stop.Token;
                using var client = await _listener.AcceptTcpClientAsync(ct);
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, leaveOpen: true);

                Assert.Equal("POST /v1/embeddings HTTP/1.1", await reader.ReadLineAsync(ct));
                int length = 0;
                bool chunked = false;
                while (await reader.ReadLineAsync(ct) is { Length: > 0 } header)
                {
                    if (header.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        length = int.Parse(header["Content-Length:".Length..], CultureInfo.InvariantCulture);
                    if (header.Equals("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase))
                        chunked = true;
                }

                if (chunked)
                {
                    while (true)
                    {
                        length = Convert.ToInt32(await reader.ReadLineAsync(ct), 16);
                        Assert.Equal(length, await reader.ReadBlockAsync(new char[length].AsMemory(), ct));
                        Assert.Equal(string.Empty, await reader.ReadLineAsync(ct));
                        if (length == 0)
                            break;
                    }
                }
                else
                {
                    Assert.Equal(length, await reader.ReadBlockAsync(new char[length].AsMemory(), ct));
                }

                Interlocked.Increment(ref _requestCount);
                await stream.WriteAsync(
                    "HTTP/1.1 503 Service Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(), ct);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            try
            {
                await _serve;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
            }
            finally
            {
                _listener.Stop();
                _stop.Dispose();
            }
        }
    }
}
