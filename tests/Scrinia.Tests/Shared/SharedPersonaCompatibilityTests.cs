using FluentAssertions;
using Scrinia.Core;

namespace Scrinia.Tests.Shared;

public sealed class SharedPersonaCompatibilityTests
{
    private const string ValidMetadata = """
        {"address":"/agent/old","artifactKey":"artifacts/agent/old.nmp2","contentPreview":"sundial","keywords":["sundial"],"extension":42}
        """;

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task RecallListAndForget_PreservePhysicalRepresentation(bool markdown, bool nmp)
    {
        using var fixture = new SharedOperationFixture();
        if (markdown) LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "old", "markdown body", "{\"extra\":42}");
        if (nmp) await SeedNmp(fixture.BaseRoot, ValidMetadata);
        var tools = fixture.Restart();
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        string recall = await tools.Recall("team", "/agent/old");
        recall.Should().Contain(markdown ? "markdown body" : "nmp body").And.Contain("retired");
        string inventory = await tools.List("team");
        if (markdown) inventory.Should().Contain(".md");
        if (nmp) inventory.Should().Contain(".nmp2");
        LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
        string result = await tools.Forget("team", "/agent/old");
        if (markdown && nmp)
        {
            recall.Should().Contain("legacy").And.NotContain("nmp body");
            inventory.Should().Contain("conflict");
            result.Should().Contain("LEGACY_PERSONA_CONFLICT").And.Contain("mutation: none").And.Contain("manually");
            LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
        }
        else
        {
            result.Should().Contain("mutation: applied");
            (await fixture.Restart().Recall("team", "/agent/old")).Should().Contain("SHARED_ENTRY_NOT_FOUND");
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    public async Task Inventory_ReportsUnvalidatedNmpWithoutServingIt(string? metadata)
    {
        using var fixture = new SharedOperationFixture();
        await SeedNmp(fixture.BaseRoot, metadata);
        var tools = fixture.Restart();
        (await tools.List("team")).Should().Contain("/agent/old").And.Contain(".nmp2").And.Contain("unavailable");
        (await tools.Recall("team", "/agent/old")).Should().Contain("SHARED_ENTRY_CORRUPT").And.NotContain("nmp body");
    }

    [Fact]
    public async Task TargetedPersonaSearch_PreservesLegacyAccessAndRetirementLabels()
    {
        using var fixture = new SharedOperationFixture();
        await SeedNmp(fixture.BaseRoot, ValidMetadata);
        LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "elsewhere", "sundial");
        var tools = fixture.Restart();
        (await tools.Search("sundial", "team", pathPrefix: "/agent")).Should().Contain("/agent/old")
            .And.Contain("retired").And.NotContain("elsewhere").And.NotContain("remember(").And.Contain("followUp: []");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MarkdownFirstRecall_KeepsExistingSharedBodyAndSidecarValidation(bool invalidBody)
    {
        using var fixture = new SharedOperationFixture();
        LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "old", "markdown body", "{");
        if (invalidBody)
            File.WriteAllBytes(Path.Combine(PathRouter.ToFileEntityDir("agent", fixture.BaseRoot), "old.md"), [0xff]);
        await SeedNmp(fixture.BaseRoot, ValidMetadata);
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        var recall = await fixture.Restart().Recall("team", "/agent/old");
        if (invalidBody) recall.Should().Contain("SHARED_ENTRY_CORRUPT");
        else recall.Should().Contain("markdown body").And.Contain("legacy representation");
        recall.Should().NotContain("nmp body");
        LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task CaseDistinctAndUnvalidatedPeers_CannotBeDeletedTogether()
    {
        using var fixture = new SharedOperationFixture();
        await SeedNmp(fixture.BaseRoot, null);
        LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "OLD", "markdown body");
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        var tools = fixture.Restart();
        (await tools.List("team")).Should().Contain("/agent/OLD").And.Contain("/agent/old").And.Contain("unavailable").And.Contain("conflict");
        (await tools.Recall("team", "/agent/OLD")).Should().Contain("SHARED_ENTRY_CORRUPT").And.NotContain("nmp body");
        (await tools.Forget("team", "/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT").And.Contain("mutation: none");
        LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    private static async Task SeedNmp(string root, string? metadata)
    {
        using var store = FileMemoryStore.CreateShared(root);
        await LegacyPersonaFixture.SeedLegacyAsync(store, "old", "nmp body");
        if (metadata is not null)
            File.WriteAllText(Path.Combine(PathRouter.ToStoreDir("local:agent", root), "old.meta.json"), metadata);
    }
}
