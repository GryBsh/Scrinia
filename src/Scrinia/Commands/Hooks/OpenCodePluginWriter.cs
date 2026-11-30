using System.ComponentModel;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;
using Scrinia.Core.Process;
using Scrinia.Mcp;

namespace Scrinia.Commands.Hooks;

/// <summary>
/// Generates the OpenCode plugin (<c>.opencode/plugin/scrinia.ts</c>) that delivers the per-turn
/// memory hint. A bounded version probe selects the v1 transform plugin or the v2 context plugin.
/// OpenCode natively reads AGENTS.md and speaks MCP; the plugin delegates memory operations to scri.
///
/// <para>The plugin bodies live in embedded TypeScript templates so they can be edited independently
/// of this installer. Each template carries a
/// <c>$$__SCRI__$$</c> placeholder that install replaces with the absolute <c>scri</c> path (the plugin
/// runs in a child process whose PATH may not contain scrinia).</para>
///
/// <para>Only a marked scrinia-owned file may be replaced or removed. Unknown CLI versions leave
/// existing files untouched; full generated-content comparison detects stale plugin APIs.</para>
/// </summary>
public sealed class OpenCodePluginWriter : IAgentArtifactInstaller
{
    private const string MarkerLine = "// scrinia-managed: per-turn memory hint plugin";
    private const string EmbeddedPluginPath = "plugins/opencode/scrinia.ts";
    private const string EmbeddedV2PluginPath = "plugins/opencode/scrinia-v2.ts";
    private const string ScriPlaceholder = "$$__SCRI__$$";
    private readonly IProcessRunner _runner;
    private readonly Lazy<string?> _templatePath;

    public OpenCodePluginWriter(IProcessRunner? runner = null)
    {
        _runner = runner ?? new ProcessRunner();
        _templatePath = new Lazy<string?>(ProbeTemplatePath);
    }

    public string Name => "OpenCode plugin";

    public bool Applies(string workspaceRoot) => _runner.IsExecutableOnPath("opencode");

    public bool Install(string workspaceRoot)
    {
        string path = PluginPath(workspaceRoot);
        try
        {
            if (File.Exists(path) && !File.ReadAllText(path).Contains(MarkerLine, StringComparison.Ordinal))
                return false;
            string? plugin = BuildPlugin();
            if (plugin is null)
                return false;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, plugin);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public bool Uninstall(string workspaceRoot)
    {
        string path = PluginPath(workspaceRoot);
        if (!File.Exists(path)) return true;
        try
        {
            // Only delete if it's our generated file — never eat a user-authored scrinia.ts.
            if (File.ReadAllText(path).Contains(MarkerLine, StringComparison.Ordinal))
                File.Delete(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public HookStatus GetStatus(string workspaceRoot)
    {
        string path = PluginPath(workspaceRoot);
        if (!File.Exists(path)) return HookStatus.NotInstalled;

        string content = File.ReadAllText(path);
        if (!content.Contains(MarkerLine, StringComparison.Ordinal)) return HookStatus.NotInstalled;
        // A matching executable path does not prove the installed plugin API or body is current.
        return string.Equals(content, BuildPlugin(), StringComparison.Ordinal)
            ? HookStatus.Installed : HookStatus.Drift;
    }

    private static string PluginPath(string workspaceRoot) =>
        Path.Combine(workspaceRoot, ".opencode", "plugin", "scrinia.ts");

    /// <summary>
    /// The raw executable path encoded for the template's JavaScript string literal. Do not trim
    /// quotes from a real filename or embed shell quoting: both plugin APIs pass an executable path.
    /// </summary>
    private static string ScriPathEscaped()
    {
        string path = Environment.ProcessPath ?? "scri";
        if (OperatingSystem.IsWindows())
            path = path.Replace('\\', '/');
        return EscapeJavaScriptString(path);
    }

    internal static string EscapeJavaScriptString(string value) => JavaScriptEncoder.Default.Encode(value);

    private string? ProbeTemplatePath()
    {
        try
        {
            string? executable = _runner.ResolveExecutable("opencode");
            if (executable is null)
                return null;

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            ProcessResult result = _runner.RunAsync(executable, ["--version"], null, timeout.Token)
                .WaitAsync(timeout.Token).GetAwaiter().GetResult();
            if (result.ExitCode != 0 || result.TimedOut || result.Stdout.Length > 256)
                return null;

            Match version = Regex.Match(result.Stdout.Trim(),
                @"\A(?:opencode[ \t]+)?v?(?<major>[12])\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?(?:\+[A-Za-z0-9.-]+)?\z",
                RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
            return version.Success
                ? version.Groups["major"].Value == "2" ? EmbeddedV2PluginPath : EmbeddedPluginPath
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception
            or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Loads the embedded plugin template and substitutes the <c>$$__SCRI__$$</c> placeholder with the
    /// resolved executable path. The template (<c>plugins/opencode/scrinia.ts</c>) carries the marker
    /// line and all hint logic so it can be edited as real TypeScript, independent of this installer.
    /// </summary>
    private string? BuildPlugin()
    {
        string? templatePath = _templatePath.Value;
        if (templatePath is null)
            return null;
        string template = EmbeddedPrompts.Load(templatePath)
            ?? throw new InvalidOperationException(
                $"Embedded plugin '{templatePath}' not found — check Scrinia.Mcp resource globs.");
        return template.Replace(ScriPlaceholder, ScriPathEscaped(), StringComparison.Ordinal);
    }
}
