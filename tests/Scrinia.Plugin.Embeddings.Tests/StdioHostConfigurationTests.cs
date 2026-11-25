using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using FluentAssertions;
using Scrinia.Core.Configuration;
using Xunit;

namespace Scrinia.Plugin.Embeddings.Tests;

public sealed class StdioHostConfigurationTests
{
    [Theory]
    [InlineData("workspace", "true")]
    [InlineData("shared", "true")]
    [InlineData("embeddings", "true")]
    [InlineData("workspace", "not-a-boolean")]
    [InlineData("shared", "not-a-boolean")]
    [InlineData("embeddings", "not-a-boolean")]
    public async Task Real_stdio_hosts_load_startup_configuration_without_registering_reload_watchers(string host, string ambientReload)
    {
        using var fixture = new HostFixture(host, ambientReload);
        var result = await fixture.RunAsync();

        result.ExitCode.Should().Be(0, result.Output);
        using JsonDocument captured = JsonDocument.Parse(await File.ReadAllTextAsync(fixture.Report));
        JsonElement snapshot = captured.RootElement;
        snapshot.GetProperty("ContentRoot").GetString().Should().Be(fixture.ContentRoot);
        snapshot.GetProperty("InitialValue").GetString().Should().Be("initial",
            "startup JSON must still load from the environment-selected content root");
        JsonElement[] providers = snapshot.GetProperty("JsonProviders").EnumerateArray().ToArray();
        providers.Should().NotBeEmpty("the real host must retain its default JSON configuration sources");
        providers.Should().AllSatisfy(provider => provider.GetProperty("ReloadOnChange").GetBoolean().Should().BeFalse());
        snapshot.GetProperty("ReloadObserved").GetBoolean().Should().BeFalse();
        snapshot.GetProperty("ValueAfterChange").GetString().Should().Be("initial");
    }

    [Theory]
    [InlineData("workspace")]
    [InlineData("shared")]
    [InlineData("embeddings")]
    public async Task Real_stdio_hosts_still_reject_invalid_startup_json(string host)
    {
        using var fixture = new HostFixture(host, "false");
        await File.WriteAllTextAsync(fixture.AppSettings, "{ invalid at startup");
        var result = await fixture.RunAsync();

        result.ExitCode.Should().NotBe(0);
        result.Output.Should().Contain("Failed to load configuration from file");
        result.Output.Should().Contain(fixture.AppSettings);
        File.Exists(fixture.Report).Should().BeFalse("invalid startup configuration must fail before HostBuilt");
    }

    private sealed class HostFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scrinia-host-config-" + Guid.NewGuid().ToString("N"));
        private readonly ProcessStartInfo _start;
        public string ContentRoot { get; }
        public string AppSettings { get; }
        public string Report { get; }

        public HostFixture(string host, string reload)
        {
            string workspace = Path.Combine(_root, "workspace");
            string home = Path.Combine(_root, "home");
            string temp = Path.Combine(_root, "temp");
            ContentRoot = Path.Combine(_root, "host-config");
            Report = Path.Combine(_root, "host.json");
            foreach (string directory in new[] { workspace, home, ContentRoot, temp })
                Directory.CreateDirectory(directory);
            Directory.CreateDirectory(Path.Combine(workspace, ".git"));
            // Content root differs from CWD, proving host environment defaults survive.
            File.WriteAllText(Path.Combine(workspace, "appsettings.json"), "{}");
            AppSettings = Path.Combine(ContentRoot, "appsettings.json");
            File.WriteAllText(AppSettings, "{\"Probe\":\"initial\"}");

            _start = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = workspace,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            _start.Environment.Clear();
            foreach (string key in new[] { "PATH", "SystemRoot", "WINDIR", "ComSpec", "PATHEXT", "DOTNET_ROOT", "DOTNET_ROOT_X64" })
                if (Environment.GetEnvironmentVariable(key) is { } value)
                    _start.Environment[key] = value;
            _start.Environment["SCRINIA_HOME"] = home;
            _start.Environment["SCRINIA_WORKSPACE_TRACKING"] = "local";
            _start.Environment["SCRINIA_EMBEDDINGS_PROVIDER"] = "none";
            _start.Environment["DOTNET_ENVIRONMENT"] = "Production";
            _start.Environment["DOTNET_CONTENTROOT"] = ContentRoot;
            _start.Environment["DOTNET_hostBuilder__reloadConfigOnChange"] = reload;
            _start.Environment["DOTNET_USE_POLLING_FILE_WATCHER"] = "false";
            _start.Environment["TMP"] = temp;
            _start.Environment["TEMP"] = temp;

            string processAssembly = typeof(StdioHostConfigurationTests).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "TestProcessPath").Value!;
            File.Exists(processAssembly).Should().BeTrue("the current build must supply its test-process utility");
            _start.ArgumentList.Add(processAssembly);
            _start.ArgumentList.Add("stdio-host-configuration");
            _start.ArgumentList.Add(host);
            _start.ArgumentList.Add(workspace);
            _start.ArgumentList.Add(Report);
            _start.ArgumentList.Add(typeof(StdioHostConfigurationTests).Assembly
                .GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "EmbeddingsCliPath").Value!);

            if (host == "shared")
            {
                string sharedRoot = Path.Combine(_root, "shared");
                Directory.CreateDirectory(Path.Combine(sharedRoot, ".git"));
                Directory.CreateDirectory(Path.Combine(sharedRoot, ".scrinia"));
                File.WriteAllText(Path.Combine(sharedRoot, ".scrinia", ".gitignore"), ManagedIgnoreBlock.ProjectGit);
                new HomeConfigStore().Save(home, new HomeConfig
                {
                    SchemaVersion = 1,
                    SharedBases = new SharedBasesMap { ["fixture"] = new() { Root = sharedRoot } },
                });
                Directory.CreateDirectory(Path.Combine(workspace, ".scrinia"));
                File.WriteAllText(Path.Combine(workspace, ".scrinia", "config.json"),
                    "{\"Scrinia:Workspace:Tracking\":\"local\",\"Scrinia:Shared:Enabled\":\"fixture\"}");
            }
        }

        public async Task<(int ExitCode, string Output)> RunAsync()
        {
            using var process = Process.Start(_start) ?? throw new InvalidOperationException("The host probe did not start.");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            process.StandardInput.Close();
            try
            {
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                return (process.ExitCode, await stdout.WaitAsync(TimeSpan.FromSeconds(5)) + await stderr.WaitAsync(TimeSpan.FromSeconds(5)));
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
                }
            }
        }

        public void Dispose()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
    }
}
