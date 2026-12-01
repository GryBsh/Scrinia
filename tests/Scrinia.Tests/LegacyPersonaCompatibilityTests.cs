using FluentAssertions;
using Scrinia.Core;
using Scrinia.Core.Models;
using Scrinia.Mcp;

namespace Scrinia.Tests;

public sealed class LegacyPersonaCompatibilityTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LegacyRecall_DoesNotPromoteOrRewriteIndex(bool bom)
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", (bom ? "\uFEFF" : "") + "archived body");
        string index = Path.Combine(PathRouter.ToStoreDir("local:agent", scope.WorkspaceDir), "index.json");
        File.WriteAllText(index, """
            {"v":3,"entries":[{"Name":"old","Uri":"file:///old.nmp2","ChunkCount":1,"CreatedAt":"2026-08-01T00:00:00Z","ContentPreview":"archived body"}]}
            """);
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        var recall = await new ScriniaMcpTools().MemoryRecall("/agent/old");
        ResponseParser.Parse(recall).Content.Should().Be("archived body");
        recall.Should().Contain("retired");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false, "{}")]
    [InlineData(true, "{\"extension\":{\"nested\":true}}")]
    public async Task Collision_RecallsMarkdownListsBothAndRefusesForget(bool bom, string metadata)
    {
        using var scope = new TestHelpers.StoreScope();
        LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "old", (bom ? "\uFEFF" : "") + "markdown body", metadata);
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "nmp body");
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        var tools = new ScriniaMcpTools();
        (await tools.MemoryRecall("/agent/old")).Should().Contain("markdown body").And.Contain("legacy").And.NotContain("nmp body");
        (await tools.MemoryRecall("/agent/")).Should().Contain(".md").And.Contain(".nmp2").And.Contain("conflict");
        (await tools.MemoryForget("/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT").And.Contain("manually");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnambiguousForget_UsesTheMatchingRepresentation(bool markdown)
    {
        using var scope = new TestHelpers.StoreScope();
        if (markdown) LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "old", "markdown body");
        else await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "nmp body");
        string directory = markdown ? PathRouter.ToFileEntityDir("agent", scope.WorkspaceDir)
            : PathRouter.ToStoreDir("local:agent", scope.WorkspaceDir);
        string history = Directory.CreateDirectory(Path.Combine(directory, "versions")).FullName;
        string archive = Path.Combine(history, markdown ? "old_001.md" : "old_001.nmp2");
        File.WriteAllText(archive, "historical body");
        LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "other", "untouched");
        var tools = new ScriniaMcpTools();
        (await tools.MemoryForget("/agent/old")).Should().Contain("forgotten");
        (await tools.MemoryRecall("/agent/old")).Should().Contain("NOT_FOUND");
        File.Exists(archive).Should().Be(!markdown);
        (await tools.MemoryRecall("/agent/other")).Should().Contain("untouched");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ColdMixedLayout_LeavesLegacyTreesAndRecoveryEvidenceInPlace(bool blocked)
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "private body");
        string unrelated = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", "topics", "misc")).FullName;
        File.WriteAllText(Path.Combine(unrelated, "untouched.nmp2"), "old layout");
        if (blocked)
            File.WriteAllText(Path.Combine(PathRouter.ToStoreDir("local:agent", scope.WorkspaceDir), ".restore-journal.json"), "{");
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        using var coldStore = new FileMemoryStore(scope.WorkspaceDir);
        MemoryStoreContext.Current = coldStore;
        var result = await new ScriniaMcpTools().MemoryRecall("/agent/old");
        if (blocked) result.Should().Contain("RECOVERY").And.NotContain("private body");
        else result.Should().Contain("private body");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("old")]
    [InlineData("other")]
    public async Task UnresolvedMarkdownRecovery_BlocksOnlyUnprovenFallbackAndDeletion(string evidenceSubject)
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "private body");
        string directory = Directory.CreateDirectory(PathRouter.ToFileEntityDir("agent", scope.WorkspaceDir)).FullName;
        string id = Guid.NewGuid().ToString("N");
        string evidence = Path.Combine(directory, $".file-entity-{id}.recovery");
        if (evidenceSubject == "corrupt") File.WriteAllText(evidence, "{");
        else
        {
            string body = Path.Combine(directory, evidenceSubject + ".md");
            string meta = Path.ChangeExtension(body, ".meta.json");
            var mutation = new FileEntityMutation("agent", evidenceSubject, body, meta,
                Path.Combine(directory, "versions"), [], null, false, false);
            var envelope = new FileEntityTransactionCoordinator(scope.WorkspaceDir).CreateEnvelope(mutation,
                RawMemberSnapshot.Capture(body, false, []), RawMemberSnapshot.Capture(meta, false, []),
                id, evidence, null, null);
            File.WriteAllBytes(evidence, RecoveryEnvelopeCodec.Serialize(envelope));
        }
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        var tools = new ScriniaMcpTools();
        string recall = await tools.MemoryRecall("/agent/old");
        if (evidenceSubject == "other")
        {
            recall.Should().Contain("private body");
            LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
            (await tools.MemoryForget("/agent/old")).Should().Contain("forgotten");
            File.ReadAllBytes(evidence).Should().Equal(before["agent/" + Path.GetFileName(evidence)]);
            return;
        }
        recall.Should().Contain("RECOVERY").And.NotContain("private body");
        (await tools.MemoryForget("/agent/old")).Should().Contain("RECOVERY");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task UnadmittedCustomStore_RefusesNmpDeletionWithoutChangingFiles()
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "nmp body");
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        MemoryStoreContext.Current = new CustomStore(scope.WorkspaceDir);
        (await new ScriniaMcpTools().MemoryForget("/agent/old")).Should().Contain("NOT_SUPPORTED");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    private sealed class CustomStore(string root) : TestDoubles.FakeMemoryStore
    {
        public override string WorkspaceRoot => root;
    }

    [Fact]
    public async Task Inventory_IncludesSidecarlessAndCaseDistinctMembers()
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "legacy");
        string path = Path.Combine(PathRouter.ToStoreDir("local:agent", scope.WorkspaceDir), "OLD.nmp2");
        bool caseSensitive = !File.Exists(path);
        if (caseSensitive) File.Copy(Path.Combine(Path.GetDirectoryName(path)!, "old.nmp2"), path);
        var tools = new ScriniaMcpTools();
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        string listing = await tools.MemoryRecall("/agent/");
        listing.Should().Contain("/agent/old").And.Contain(".nmp2");
        if (caseSensitive)
        {
            listing.Should().Contain("/agent/OLD");
            (await tools.MemoryForget("/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT");
        }
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task EscapingPersonaBody_IsRefusedWithoutServingOrDeletingTheTarget()
    {
        using var scope = new TestHelpers.StoreScope();
        string directory = Directory.CreateDirectory(PathRouter.ToFileEntityDir("agent", scope.WorkspaceDir)).FullName;
        string target = Path.Combine(scope.WorkspaceDir, "outside.txt");
        File.WriteAllText(target, "outside secret");
        string link = Path.Combine(directory, "old.md");
        File.CreateSymbolicLink(link, target);
        try
        {
            var tools = new ScriniaMcpTools();
            foreach (string result in new[] { await tools.MemoryRecall("/agent/old"), await tools.MemoryForget("/agent/old") })
                result.Should().Contain(ErrorCodes.ScopeContainmentForbidden).And.NotContain("outside secret");
            File.ReadAllText(target).Should().Be("outside secret");
            new FileInfo(link).LinkTarget.Should().NotBeNull();
        }
        finally { File.Delete(link); }
    }

    [Fact]
    public async Task TrailingSlashSelector_IsLimitedToPersonaInventoryReads()
    {
        using var scope = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        (await tools.MemoryRecall("/ordinary/")).Should().Contain("MALFORMED_ADDRESS");
        (await tools.MemoryForget("/agent/")).Should().Contain("MALFORMED_ADDRESS");
        (await tools.MemoryRemember("/agent/", ["body"], description: "metadata")).Should().Contain("MALFORMED_ADDRESS");
    }

    [Fact]
    public async Task TargetedPersonaSearch_PreservesLegacyAccessAndRetirementLabels()
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "body");
        var tools = new ScriniaMcpTools();
        foreach (string response in new[] { await tools.MemorySearch("old", pathPrefix: "/agent/"), await tools.MemoryRecall("/agent/") })
        {
            response.Should().Contain("/agent/old").And.Contain("retired").And.NotContain("remember(");
            ResponseParser.Parse(response).FollowUp.Should().BeEmpty();
        }
    }
}
