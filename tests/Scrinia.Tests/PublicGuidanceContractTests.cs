using System.ComponentModel;
using System.Reflection;
using Scrinia.Commands.Hooks;
using Scrinia.Mcp;
using Scrinia.TestDoubles;
using Xunit;

namespace Scrinia.Tests;

public sealed class PublicGuidanceContractTests
{
    [Fact]
    public void Living_guidance_publishes_strict_migration_contract()
    {
        string root = RepoPaths.Root();
        string guidance = string.Join('\n',
            "docs/getting-started.md",
            "docs/cli-reference.md",
            "docs/plugin-authoring.md",
            "docs/troubleshooting.md",
            "CHANGELOG.md")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(path => File.ReadAllText(Path.Combine(root, path)))
            .Aggregate((left, right) => left + "\n" + right);

        Assert.Contains("MALFORMED_ADDRESS", guidance, StringComparison.Ordinal);
        Assert.Contains("BUNDLE_RECOVERY_REQUIRED", guidance, StringComparison.Ordinal);
        Assert.Contains("scrinia.embeddings.protocol = 1", guidance, StringComparison.Ordinal);
        Assert.Contains("Scrinia:Search:CandidateLimit", guidance, StringComparison.Ordinal);
        Assert.Contains("quarantine", guidance, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("reindex", guidance, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("partial import succeeded", guidance, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Guidance_ExplainsRetirementWithoutAdvertisingPersonaWrites()
    {
        string root = RepoPaths.Root();
        string[] livingDocs = ["README.md", "AGENTS.md", "docs/getting-started.md", "docs/cli-reference.md",
            "docs/troubleshooting.md", "docs/multi-user-setup.md"];
        (string Name, string Text)[] surfaces =
        [
            ("embedded guide", EmbeddedPrompts.LoadGuide()!),
            ("installed memory skill", EmbeddedPrompts.Load("prompts/scrinia-memory-skill.md")!),
            ("Markdown primer", ScriniaPrimer.MarkdownBody),
            ("MCP instructions", ScriniaPrimer.McpInstructions),
            ("guide tool", ToolDescription(nameof(ScriniaMcpTools.Guide))),
            ("remember tool", ToolDescription(nameof(ScriniaMcpTools.MemoryRemember))),
            .. livingDocs.Select(path => (path, File.ReadAllText(Path.Combine(root, path))))
        ];

        Assert.All(surfaces, surface =>
        {
            Assert.Contains("/agent/", surface.Text, StringComparison.Ordinal);
            Assert.Contains("legacy", surface.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("harness", surface.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Reserve /agent/", surface.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Reserve `/agent/", surface.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/agent/profile", surface.Text, StringComparison.OrdinalIgnoreCase);
        });

        string guide = EmbeddedPrompts.LoadGuide()!;
        Assert.Contains("/projects/website/launch", guide, StringComparison.Ordinal);
        Assert.Contains("recall({ path: '/skill/qa' })", guide, StringComparison.Ordinal);
        string recall = ToolDescription(nameof(ScriniaMcpTools.MemoryRecall));
        Assert.Contains("/findings/SEC-001", recall, StringComparison.Ordinal);
        Assert.Contains("/skill/qa", recall, StringComparison.Ordinal);
        Assert.Contains("legacy /agent/", recall, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("legacy /agent/", ToolDescription(nameof(ScriniaMcpTools.MemoryForget)),
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("persona", ToolDescription(nameof(ScriniaMcpTools.MemoryRestore)),
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("legacy", typeof(ScriniaMcpTools).GetMethod(nameof(ScriniaMcpTools.MemoryRemember))!
            .GetParameters().Single(parameter => parameter.Name == "path")
            .GetCustomAttribute<DescriptionAttribute>()!.Description, StringComparison.OrdinalIgnoreCase);

        foreach (string skill in new[] { "evolutionary", "self-reflector" })
        {
            string prompt = EmbeddedPrompts.Load($"skills/{skill}.md")!;
            Assert.Contains("harness", prompt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("/agent/", prompt, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void GeneratedAgentsMd_CarriesHarnessGuidanceAsAWorkspaceFile()
    {
        using var scope = new TestHelpers.StoreScope();
        var writer = new AgentsMdWriter();

        Assert.True(writer.Install(scope.WorkspaceDir));

        string instructions = File.ReadAllText(Path.Combine(scope.WorkspaceDir, "AGENTS.md"));
        Assert.Contains("guide()", instructions, StringComparison.Ordinal);
        Assert.Contains("harness", instructions, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("legacy", instructions, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(scope.WorkspaceDir, ".scrinia", "agent")));
    }

    private static string ToolDescription(string methodName) =>
        typeof(ScriniaMcpTools).GetMethod(methodName)!.GetCustomAttribute<DescriptionAttribute>()!.Description;
}
