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
    public async Task TwoUnavailablePersonaRowsReportBothConflicts()
    {
        using var fixture = new SharedOperationFixture();
        await SeedNmp(fixture.BaseRoot, "invalid");
        LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "old", "body");
        File.WriteAllBytes(Path.Combine(PathRouter.ToFileEntityDir("agent", fixture.BaseRoot), "old.md"), [0xff]);
        var tools = fixture.Restart();
        string list = await tools.List("team");
        list.Should().Contain(".md, unavailable, SHARED_ENTRY_CORRUPT, conflict");
        list.Should().Contain(".nmp2, unavailable, SHARED_ENTRY_CORRUPT, conflict");
        (await tools.List("absent")).Should().NotContain("/agent/old").And.NotContain(fixture.BaseRoot);
    }

    [Theory]
    [InlineData("/agent/old", false)]
    [InlineData("/ag..ent/old", true)]
    public async Task CompactRefusesValidatedNmpIncludingMultipleChunks(string path, bool multiple)
    {
        using var fixture = new SharedOperationFixture();
        await SeedNmp(fixture.BaseRoot, ValidMetadata);
        if (multiple)
        {
            using var files = FileMemoryStore.CreateShared(fixture.BaseRoot);
            await files.StoreAsync(Core.Models.MemoryWrite.Create(Core.Models.MemoryAddress.Parse("/agent/old"), "local:agent", ["one", "two"]));
        }
        var tools = fixture.Restart();
        (await tools.Recall("team", path)).Should().Contain(multiple ? "two" : "nmp body");
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        (await tools.Compact("team", path)).Should().Contain("RESERVED_PATH_OPERATION_FORBIDDEN").And.Contain("mutation: none");
        LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HiddenHistoricalPersona_RemainsPrivateAndProtectsCurrentPeerFromForget(bool markdown)
    {
        using var fixture = new SharedOperationFixture();
        string directory = Directory.CreateDirectory(Path.Combine(fixture.BaseRoot, ".scrinia", "topics", "agent")).FullName;
        File.WriteAllText(Path.Combine(directory, "old.nmp2"), Scrinia.Core.Encoding.Nmp2ChunkedEncoder.Encode("hidden historical note"));
        var hiddenOnly = fixture.Restart();
        (await hiddenOnly.List("team")).Should().Contain("total: 0");
        (await hiddenOnly.Search("historical", "team")).Should().NotContain("/agent/old");
        (await hiddenOnly.Recall("team", "/agent/old")).Should().Contain("SHARED_ENTRY_NOT_FOUND");
        (await hiddenOnly.Forget("team", "/agent/old")).Should().Contain("SHARED_ENTRY_NOT_FOUND");
        if (markdown) LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "old", "visible original");
        else await SeedNmp(fixture.BaseRoot, ValidMetadata);
        var tools = fixture.Restart();
        (await tools.List("team")).Should().Contain("total: 1").And.NotContain("topics/agent");
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        (await tools.Forget("team", "/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT")
            .And.Contain("mutation: none").And.NotContain("hidden historical note").And.NotContain("topics/agent");
        LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("old")]
    [InlineData("other")]
    public async Task CachedSharedForget_RechecksMarkdownEvidenceBeforeDeletingNmp(string subject)
    {
        using var fixture = new SharedOperationFixture();
        await SeedNmp(fixture.BaseRoot, ValidMetadata);
        var tools = fixture.Restart();
        (await tools.Recall("team", "/agent/old")).Should().Contain("nmp body");
        string evidence = LegacyPersonaFixture.SeedMarkdownRecovery(fixture.BaseRoot, subject);
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        var result = await tools.Forget("team", "/agent/old");
        if (subject == "other")
        {
            result.Should().Contain("mutation: applied");
            File.ReadAllBytes(evidence).Should().Equal(before["agent/" + Path.GetFileName(evidence)]);
        }
        else
        {
            result.Should().Contain("SHARED_BASE_UNAVAILABLE").And.Contain("mutation: none");
            LegacyPersonaFixture.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
        }
    }

    [Theory]
    [InlineData(true, "topics/agent")]
    [InlineData(false, "topics/entity/agent")]
    public async Task FirstSharedForget_PreservesEmptyHistoricalDirectory(bool markdown, string historicalScope)
    {
        using var fixture = new SharedOperationFixture();
        if (markdown) LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "old", "markdown body");
        else await SeedNmp(fixture.BaseRoot, ValidMetadata);
        string directory = Directory.CreateDirectory(Path.Combine(fixture.BaseRoot, ".scrinia", historicalScope)).FullName;
        var tools = fixture.Restart();
        (await tools.List("team")).Should().Contain("/agent/old");
        Directory.EnumerateFileSystemEntries(directory).Should().BeEmpty();

        string result = await tools.Forget("team", "/agent/old");

        result.Should().Contain("mutation: applied");
        Directory.EnumerateFileSystemEntries(directory).Should().BeEmpty();
        (await fixture.Restart().Recall("team", "/agent/old")).Should().Contain("SHARED_ENTRY_NOT_FOUND");
    }

    [Theory]
    [InlineData(false, "topics/memory/agent", ".restore-journal.json")]
    [InlineData(true, "store/agent", "versions/.append-journal.json")]
    [InlineData(true, "memories/agent", ".restore-journal.json")]
    public async Task SharedForget_ProtectsEvidenceOnlyCompetingNmpScopes(bool markdown, string evidenceDirectory, string evidenceFile)
    {
        using var fixture = new SharedOperationFixture();
        if (markdown) LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "old", "markdown body");
        else await SeedNmp(fixture.BaseRoot, ValidMetadata);
        var tools = fixture.Restart();
        (await tools.Recall("team", "/agent/old")).Should().Contain(markdown ? "markdown body" : "nmp body");
        string directory = Directory.CreateDirectory(Path.Combine(fixture.BaseRoot, ".scrinia", evidenceDirectory)).FullName;
        string journal = Path.Combine(directory, evidenceFile);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        File.WriteAllText(journal, "{");
        // Historical journals can participate in the fingerprint. Open with that exact
        // generation so a stale-base refusal cannot mask an evidence-admission failure.
        if (evidenceDirectory != "memories/agent")
        {
            tools = fixture.Restart();
            (await tools.List("team")).Should().Contain("total: 1");
        }
        var before = LegacyPersonaFixture.Snapshot(fixture.BaseRoot);
        string result = await tools.Forget("team", "/agent/old");
        result.Should().Contain("SHARED_BASE_UNAVAILABLE").And.Contain("mutation: none")
            .And.NotContain("markdown body").And.NotContain("nmp body");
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
