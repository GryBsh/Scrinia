using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Scrinia.Commands;

namespace Scrinia.TestProcess;

internal static class HostConfigurationCommands
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args.Length != 4)
            throw new ArgumentException("Expected host kind, workspace, report and current-build plugin assembly.");
        using var observer = new HostObserver(args[2]);
        using var subscription = DiagnosticListener.AllListeners.Subscribe(observer);
        try
        {
            switch (args[0])
            {
                case "workspace":
                    await new ScriniaCommands().Serve(args[1], noAutoSetup: true);
                    break;
                case "shared":
                    await new SharedServeCommands().Serve(args[1]);
                    break;
                case "embeddings":
                    await InvokePluginAsync(args[3]);
                    break;
                default:
                    throw new ArgumentException("Unknown host kind.");
            }
        }
        catch (OperationCanceledException) when (observer.Captured)
        {
            // StopApplication at HostBuilt cancels startup before stdio starts.
            // The real RunAsync/finally paths still dispose their host resources.
        }
        return observer.Captured ? 0 : throw new InvalidOperationException("The real entry point did not build a host.");
    }

    private static async Task InvokePluginAsync(string assemblyPath)
    {
        var resolver = new AssemblyDependencyResolver(assemblyPath);
        Assembly? Resolve(AssemblyLoadContext context, AssemblyName name) => resolver.ResolveAssemblyToPath(name) is { } path
            ? context.LoadFromAssemblyPath(path) : null;
        AssemblyLoadContext.Default.Resolving += Resolve;
        try
        {
            var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(assemblyPath);
            try
            {
                object? result = assembly.EntryPoint!.Invoke(null, [Array.Empty<string>()]);
                if (result is Task task)
                    await task;
            }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(error.InnerException).Throw();
            }
        }
        finally
        {
            AssemblyLoadContext.Default.Resolving -= Resolve;
        }
    }

    private sealed class HostObserver(string report) : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private readonly List<IDisposable> _subscriptions = [];
        public bool Captured { get; private set; }

        public void OnNext(DiagnosticListener listener)
        {
            if (listener.Name == "Microsoft.Extensions.Hosting")
                _subscriptions.Add(listener.Subscribe(this));
        }

        public void OnNext(KeyValuePair<string, object?> notification)
        {
            if (notification.Key != "HostBuilt" || notification.Value is not IHost host)
                return;

            var configuration = (IConfigurationRoot)host.Services.GetRequiredService<IConfiguration>();
            string contentRoot = host.Services.GetRequiredService<IHostEnvironment>().ContentRootPath;
            var providers = configuration.Providers.OfType<JsonConfigurationProvider>()
                .Select(provider => new { provider.Source.Path, provider.Source.ReloadOnChange }).ToArray();
            string? initial = configuration["Probe"];
            using var reloaded = new ManualResetEventSlim();
            using var registration = configuration.GetReloadToken().RegisterChangeCallback(_ => reloaded.Set(), null);
            File.WriteAllText(Path.Combine(contentRoot, "appsettings.json"), "{\"Probe\":\"changed\"}");
            bool observed = reloaded.Wait(TimeSpan.FromSeconds(1));
            File.WriteAllText(report, JsonSerializer.Serialize(new
            {
                ContentRoot = contentRoot,
                InitialValue = initial,
                JsonProviders = providers,
                ReloadObserved = observed,
                ValueAfterChange = configuration["Probe"],
            }));
            Captured = true;
            host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void Dispose()
        {
            foreach (IDisposable subscription in _subscriptions)
                subscription.Dispose();
        }
    }
}
