using FluentAssertions;
using Scrinia.Core.Process;
using Scrinia.Commands.Hooks;
using Scrinia.Mcp;

namespace Scrinia.Tests.Hooks;

/// <summary>
/// Tests for <see cref="OpenCodePluginWriter"/> — the generated <c>.opencode/plugin/scrinia.ts</c>
/// that delivers the per-turn hint on OpenCode (which has no shell-hook channel). Owns a whole file;
/// install overwrites, uninstall deletes only our marked file.
/// </summary>
public sealed class OpenCodePluginWriterTests : IDisposable
{
    private readonly string _workspace;

    public OpenCodePluginWriterTests()
    {
        _workspace = Path.Combine(Path.GetTempPath(), $"scrinia_ocplugin_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_workspace);
    }

    public void Dispose()
    {
        try { Directory.Delete(_workspace, recursive: true); } catch { /* best-effort */ }
    }

    private string PluginPath() => Path.Combine(_workspace, ".opencode", "plugin", "scrinia.ts");
    private static OpenCodePluginWriter Writer(params string[] clisOnPath) =>
        new(new VersionProcessRunner("1.18.5", clisOnPath.Contains("opencode", StringComparer.OrdinalIgnoreCase)));

    [Fact]
    public void Applies_OnlyWhenOpenCodePresent()
    {
        Writer("opencode").Applies(_workspace).Should().BeTrue();
        Writer("claude", "codex").Applies(_workspace).Should().BeFalse();
    }

    [Fact]
    public void Install_WritesPlugin_InvokingHintWithClientFlag()
    {
        Writer("opencode").Install(_workspace).Should().BeTrue();

        File.Exists(PluginPath()).Should().BeTrue();
        string ts = File.ReadAllText(PluginPath());
        ts.Should().Contain("experimental.chat.messages.transform",
            "the prompt-aware injection point is the only one that sees the user's message");
        ts.Should().Contain("hint --client opencode",
            "the plugin shells out to the client-tailored hint on stdin (spawn block retired)");
        ts.Should().Contain("try").And.Contain("catch",
            "the experimental API must be wrapped so drift degrades to no-hint, not a crash");
        // The resolved scri path is baked in (no reliance on PATH at runtime).
        ts.Should().Contain(AgentHookSetup.ResolveScriExecutablePath().Trim('"'));
        // The placeholder must be fully substituted — none of the raw token leaks into the output.
        ts.Should().NotContain("$$__SCRI__$$",
            "the install step replaces the template placeholder with the resolved path");
    }

    [Fact]
    public void EmbeddedTemplate_IsPresent_AndCarriesMarkerAndPlaceholder()
    {
        // The plugin body is an independently-editable embedded .ts file; this guards that it's
        // embedded and stays in sync with the installer's marker/placeholder contract.
        string? template = EmbeddedPrompts.Load("plugins/opencode/scrinia.ts");
        template.Should().NotBeNull("the plugin template must be embedded in Scrinia.Mcp");
        template.Should().Contain("// scrinia-managed: per-turn memory hint plugin",
            "the marker line the installer uses to detect/own the file lives in the template");
        template.Should().Contain("$$__SCRI__$$",
            "the template carries the placeholder the installer substitutes at install time");
    }

    [Fact]
    public void Uninstall_DeletesOurFile_ButNotAUserAuthoredOne()
    {
        var writer = Writer("opencode");
        writer.Install(_workspace).Should().BeTrue();
        writer.Uninstall(_workspace).Should().BeTrue();
        File.Exists(PluginPath()).Should().BeFalse();

        // A user-authored scrinia.ts (no marker) must be left alone.
        Directory.CreateDirectory(Path.GetDirectoryName(PluginPath())!);
        File.WriteAllText(PluginPath(), "// my own plugin\nexport const X = 1\n");
        writer.Uninstall(_workspace).Should().BeTrue();
        File.Exists(PluginPath()).Should().BeTrue("uninstall must not delete a file it didn't generate");
    }

    [Fact]
    public void GetStatus_NotInstalled_ThenInstalled()
    {
        var writer = Writer("opencode");
        writer.GetStatus(_workspace).Should().Be(HookStatus.NotInstalled);
        writer.Install(_workspace).Should().BeTrue();
        writer.GetStatus(_workspace).Should().Be(HookStatus.Installed);
    }

    [Theory]
    [InlineData("opencode v2.2.7")]
    [InlineData("2.4.3\n")]
    [InlineData("opencode v2.2.7-preview.1+build.42")]
    public void Install_SelectsV2Plugin_FromResolvedCliVersion(string version)
    {
        var runner = new VersionProcessRunner(version);
        var writer = new OpenCodePluginWriter(runner);

        writer.Install(_workspace).Should().BeTrue();

        string plugin = File.ReadAllText(PluginPath());
        plugin.Should().Contain("Plugin.define");
        plugin.Should().NotContain("@opencode-ai/plugin");
        plugin.Should().NotContain("$$__SCRI__$$");
        runner.Calls.Should().Be(1);
        runner.Executable.Should().Be(runner.ResolvedPath);
        runner.Arguments.Should().Equal("--version");
        runner.Stdin.Should().BeNull();
        runner.HasCancellation.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("opencode v3.0.0")]
    [InlineData("opencode v2.2")]
    [InlineData("opencode v2.2.7\n1.18.5")]
    public void Install_UnknownVersion_PreservesExistingManagedPlugin(string version)
    {
        Writer("opencode").Install(_workspace).Should().BeTrue();
        byte[] before = File.ReadAllBytes(PluginPath());

        new OpenCodePluginWriter(new VersionProcessRunner(version)).Install(_workspace).Should().BeFalse();

        File.ReadAllBytes(PluginPath()).Should().Equal(before);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void Install_FailedVersionProbe_DoesNotCreatePlugin(int exitCode, bool timedOut)
    {
        var runner = new VersionProcessRunner("opencode v2.2.7")
        {
            Result = new ProcessResult(exitCode, "opencode v2.2.7", "", timedOut),
        };

        new OpenCodePluginWriter(runner).Install(_workspace).Should().BeFalse();

        File.Exists(PluginPath()).Should().BeFalse();
    }

    [Fact]
    public void Install_UnavailableVersionProbe_DoesNotCreatePlugin()
    {
        var runner = new VersionProcessRunner("opencode v2.2.7")
        {
            Failure = new System.ComponentModel.Win32Exception("Cannot start OpenCode"),
        };

        new OpenCodePluginWriter(runner).Install(_workspace).Should().BeFalse();

        File.Exists(PluginPath()).Should().BeFalse();
    }

    [Fact]
    public async Task Install_HangingVersionProbe_IsCancelledAndBounded()
    {
        var runner = new VersionProcessRunner("opencode v2.2.7") { WaitForCancellation = true };
        var writer = new OpenCodePluginWriter(runner);

        bool installed = await Task.Run(() => writer.Install(_workspace)).WaitAsync(TimeSpan.FromSeconds(10));

        installed.Should().BeFalse();
        runner.Token.IsCancellationRequested.Should().BeTrue();
        File.Exists(PluginPath()).Should().BeFalse();
    }

    [Fact]
    public void Install_PreservesUserAuthoredPlugin_WithoutProbingVersion()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PluginPath())!);
        byte[] original = System.Text.Encoding.UTF8.GetBytes("// my plugin\nexport default { id: 'mine' };\n");
        File.WriteAllBytes(PluginPath(), original);
        var runner = new VersionProcessRunner("opencode v2.2.7");

        new OpenCodePluginWriter(runner).Install(_workspace).Should().BeFalse();

        File.ReadAllBytes(PluginPath()).Should().Equal(original);
        runner.Calls.Should().Be(0);
    }

    [Fact]
    public void GetStatus_DetectsTemplateDrift_WithTheSameExecutablePath()
    {
        var writer = Writer("opencode");
        writer.Install(_workspace).Should().BeTrue();
        File.AppendAllText(PluginPath(), "\n// older or modified plugin\n");

        writer.GetStatus(_workspace).Should().Be(HookStatus.Drift);
    }

    [Fact]
    public void GetStatus_UpgradeFromV1ToV2_RequiresRegeneration()
    {
        Writer("opencode").Install(_workspace).Should().BeTrue();
        var upgraded = new OpenCodePluginWriter(new VersionProcessRunner("opencode v2.2.7"));

        upgraded.GetStatus(_workspace).Should().Be(HookStatus.Drift);
        upgraded.Install(_workspace).Should().BeTrue();
        upgraded.GetStatus(_workspace).Should().Be(HookStatus.Installed);
        File.ReadAllText(PluginPath()).Should().Contain("Plugin.define");
    }

    [Fact]
    public void GetStatus_UnverifiedVersion_ReportsManagedPluginAsDrift()
    {
        Writer("opencode").Install(_workspace).Should().BeTrue();

        new OpenCodePluginWriter(new VersionProcessRunner("unknown"))
            .GetStatus(_workspace).Should().Be(HookStatus.Drift);
    }

    [Fact]
    public void VersionProbe_IsReusedByOneWriter()
    {
        var runner = new VersionProcessRunner("1.18.5");
        var writer = new OpenCodePluginWriter(runner);

        writer.Install(_workspace).Should().BeTrue();
        writer.GetStatus(_workspace).Should().Be(HookStatus.Installed);
        writer.Install(_workspace).Should().BeTrue();

        runner.Calls.Should().Be(1);
    }

    [Fact]
    public void Uninstall_RemovesManagedPlugin_WithoutTheCliOrVersionProbe()
    {
        Writer("opencode").Install(_workspace).Should().BeTrue();
        var runner = new VersionProcessRunner("", installed: false)
        {
            Failure = new InvalidOperationException("No version probe should run during uninstall"),
        };

        new OpenCodePluginWriter(runner).Uninstall(_workspace).Should().BeTrue();

        File.Exists(PluginPath()).Should().BeFalse();
        runner.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("C:/Program Files/scri.exe")]
    [InlineData("/tmp/a\"b\\c\t\n\r\u2028\u2029/scri")]
    [InlineData("/tmp/mémoire/工具/scri")]
    public void ExecutablePathEncoding_RoundTripsAsAJavaScriptString(string path)
    {
        string encoded = OpenCodePluginWriter.EscapeJavaScriptString(path);

        System.Text.Json.JsonSerializer.Deserialize<string>("\"" + encoded + "\"").Should().Be(path);
        encoded.Should().NotContain("\n").And.NotContain("\r").And.NotContain("\t")
            .And.NotContain("\u2028").And.NotContain("\u2029");
    }

    [SkippableTheory]
    [InlineData("OpenCode tools", ".cmd")]
    [InlineData("OpenCode & tools", ".cmd")]
    [InlineData("OpenCode ^ ! (tools)", ".bat")]
    [InlineData("OpenCode %OS% tools", ".cmd")]
    [InlineData("OpenCode mémoire 工具", ".cmd")]
    public void Install_WindowsCommandShim_ProbesItsLiteralPath(string directoryName, string extension)
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows command shims require cmd.exe.");
        string directory = Path.Combine(_workspace, directoryName);
        Directory.CreateDirectory(directory);
        string shim = Path.Combine(directory, "opencode" + extension);
        File.WriteAllText(shim, "@echo off\r\nif not \"%~1\"==\"--version\" exit /b 9\r\n"
            + "if not \"%~2\"==\"\" exit /b 10\r\necho 1.18.5\r\n");

        var writer = new OpenCodePluginWriter(new RealShimProcessRunner(shim));

        writer.Install(_workspace).Should().BeTrue();
        File.ReadAllText(PluginPath()).Should().Contain("experimental.chat.messages.transform");
    }

    [SkippableFact]
    public async Task Install_HangingWindowsCommandShim_IsCancelledAndReaped()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows command shims require cmd.exe.");
        string shim = Path.Combine(_workspace, "opencode.cmd");
        string powershell = Path.Combine(Environment.SystemDirectory,
            "WindowsPowerShell", "v1.0", "powershell.exe");
        File.WriteAllText(shim, "@echo off\r\necho 1.18.5\r\n\"" + powershell
            + "\" -NoProfile -NonInteractive -Command \"Start-Sleep -Seconds 30\"\r\n");
        var runner = new RealShimProcessRunner(shim);
        var writer = new OpenCodePluginWriter(runner);

        bool installed = await Task.Run(() => writer.Install(_workspace)).WaitAsync(TimeSpan.FromSeconds(10));

        installed.Should().BeFalse("a version printed before a hanging process exits is not a successful probe");
        File.Exists(PluginPath()).Should().BeFalse();
        runner.LastRun.Should().NotBeNull();
        ProcessResult result = await runner.LastRun!.WaitAsync(TimeSpan.FromSeconds(5));
        result.TimedOut.Should().BeTrue("cancellation must kill the command shim and its child process");
    }

    private sealed class RealShimProcessRunner(string shim) : IProcessRunner
    {
        private readonly ProcessRunner _processes = new();
        public Task<ProcessResult>? LastRun { get; private set; }
        public bool IsExecutableOnPath(string executable) => executable == "opencode";
        public string? ResolveExecutable(string executable) => executable == "opencode" ? shim :
            executable == "cmd.exe" ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : null;
        public Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments,
            string? stdin, CancellationToken ct) => LastRun = _processes.RunAsync(executable, arguments, stdin, ct);
    }

    private sealed class VersionProcessRunner(string version, bool installed = true) : IProcessRunner
    {
        public string ResolvedPath { get; } = Path.Combine(Path.GetTempPath(), "OpenCode tools", "opencode.exe");
        public ProcessResult Result { get; init; } = new(0, version, "", false);
        public Exception? Failure { get; init; }
        public bool WaitForCancellation { get; init; }
        public int Calls { get; private set; }
        public string? Executable { get; private set; }
        public IReadOnlyList<string>? Arguments { get; private set; }
        public string? Stdin { get; private set; }
        public bool HasCancellation { get; private set; }
        public CancellationToken Token { get; private set; }

        public bool IsExecutableOnPath(string executable) => installed && executable == "opencode";
        public string? ResolveExecutable(string executable) => IsExecutableOnPath(executable) ? ResolvedPath : null;

        public async Task<ProcessResult> RunAsync(string executable, IReadOnlyList<string> arguments,
            string? stdin, CancellationToken ct)
        {
            Calls++;
            Executable = executable;
            Arguments = arguments;
            Stdin = stdin;
            HasCancellation = ct.CanBeCanceled;
            Token = ct;
            if (Failure is not null)
                throw Failure;
            if (WaitForCancellation)
                await Task.Delay(Timeout.Infinite, ct);
            return Result;
        }
    }
}
