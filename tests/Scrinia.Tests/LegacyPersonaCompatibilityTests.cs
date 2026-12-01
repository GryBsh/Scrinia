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

    [Fact]
    public async Task ForgetMarkdown_DeletesOnlyArchivesWithTheExactOwner()
    {
        using var scope = new TestHelpers.StoreScope();
        foreach (string name in new[] { "old", "old_notes" })
            LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, name, "live " + name);
        string directory = Directory.CreateDirectory(Path.Combine(
            PathRouter.ToFileEntityDir("agent", scope.WorkspaceDir), "versions")).FullName;
        const string stamp = "20261201-120000000-2";
        foreach (string name in new[] { "old", "old_notes" })
            foreach (string extension in new[] { ".md", ".meta.json" })
                File.WriteAllText(Path.Combine(directory, name + "_" + stamp + extension), name + extension);
        string ambiguous = Path.Combine(directory, "old_unknown.md");
        File.WriteAllText(ambiguous, "unknown owner");
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        (await new ScriniaMcpTools().MemoryForget("/agent/old")).Should().Contain("forgotten");
        var after = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        foreach (var (path, bytes) in before.Where(pair => pair.Key.Contains("old_notes", StringComparison.Ordinal) ||
                                                           pair.Key.EndsWith("/old_unknown.md", StringComparison.Ordinal)))
            after[path].Should().Equal(bytes);
        File.Exists(Path.Combine(directory, $"old_{stamp}.md")).Should().BeFalse();
        File.Exists(Path.Combine(directory, $"old_{stamp}.meta.json")).Should().BeFalse();
    }

    [Theory]
    [InlineData("topics/agent")]
    [InlineData("topics/entity/agent")]
    [InlineData("topics/memory/agent")]
    [InlineData("store/agent")]
    public async Task HistoricalLayout_IsReadInPlaceAndProtectsOverlappingMarkdown(string relative)
    {
        using var scope = new TestHelpers.StoreScope();
        string directory = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", relative)).FullName;
        File.WriteAllText(Path.Combine(directory, "old.nmp2"), Scrinia.Core.Encoding.Nmp2ChunkedEncoder.Encode("historical body"));
        var tools = new ScriniaMcpTools();
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        (await tools.MemoryRecall("/agent/old")).Should().Contain("historical body");
        (await tools.MemoryRecall("/agent/")).Should().Contain(relative + "/old.nmp2");
        (await tools.MemoryForget("/agent/old")).Should().Contain("NOT_SUPPORTED").And.Contain("manually");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
        LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "old", "markdown body");
        before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        (await tools.MemoryRecall("/agent/old")).Should().Contain("markdown body").And.Contain("legacy representation");
        (await tools.MemoryForget("/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("prepared")]
    [InlineData("unsupported")]
    [InlineData("unreadable")]
    public async Task HistoricalLayout_RefusesPendingOrUnverifiedEvidenceWithoutReplaying(string kind)
    {
        using var scope = new TestHelpers.StoreScope();
        string directory = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", "topics", "agent")).FullName;
        File.WriteAllText(Path.Combine(directory, "old.nmp2"), Scrinia.Core.Encoding.Nmp2ChunkedEncoder.Encode("private body"));
        var entry = new ArtifactEntry("old", "file://old", 1, 1, DateTimeOffset.UtcNow);
        var journal = RestoreJournalCodec.CreatePrepared("local:agent", [new RestoreJournalPayload(entry, [1], [2])]);
        byte[] bytes = kind switch
        {
            "prepared" => RestoreJournalCodec.Serialize(journal),
            "unsupported" => """{"format":"scrinia.restore-journal","version":99,"state":"prepared"}"""u8.ToArray(),
            _ => "{"u8.ToArray()
        };
        File.WriteAllBytes(Path.Combine(directory, ".restore-journal.json"), bytes);
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        (await new ScriniaMcpTools().MemoryRecall("/agent/old")).Should().Contain("RECOVERY").And.NotContain("private body");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("topics/agent", "memories/agent", ".restore-journal.json", "{")]
    [InlineData("store/agent", "topics/entity/agent", "versions/.append-journal.json", "{")]
    [InlineData("topics/memory/agent", "store/agent", ".restore-journal.json", "unsupported")]
    [InlineData("topics/agent", "topics/memory/agent", ".restore-journal.json", "prepared")]
    [InlineData("topics/entity/agent", "topics/agent", "coordinator", "{")]
    public async Task HistoricalRecall_RequiresEveryEquivalentNmpScopeToBeVerifiable(
        string bodyDirectory, string evidenceDirectory, string evidenceFile, string evidenceKind)
    {
        using var scope = new TestHelpers.StoreScope();
        string root = Path.Combine(scope.WorkspaceDir, ".scrinia");
        string bodyDir = Directory.CreateDirectory(Path.Combine(root, bodyDirectory)).FullName;
        File.WriteAllText(Path.Combine(bodyDir, "old.nmp2"), Scrinia.Core.Encoding.Nmp2ChunkedEncoder.Encode("private body"));
        string journalDir = Directory.CreateDirectory(Path.Combine(root, evidenceDirectory)).FullName;
        string journal = evidenceFile == "coordinator" ? MultiMemoryTransactionRecordCodec.GetPath(journalDir)
            : Path.Combine(journalDir, evidenceFile);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        if (evidenceKind == "prepared")
        {
            var entry = new ArtifactEntry("old", "file://old", 1, 1, DateTimeOffset.UtcNow);
            File.WriteAllBytes(journal, RestoreJournalCodec.Serialize(RestoreJournalCodec.CreatePrepared(
                "local:agent", [new RestoreJournalPayload(entry, [1], [2])])));
        }
        else File.WriteAllText(journal, evidenceKind == "unsupported"
            ? """{"format":"scrinia.recovery","version":99}""" : evidenceKind);

        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        var recall = await new ScriniaMcpTools().MemoryRecall("/agent/old");
        recall.Should().Contain("RECOVERY_BLOCKED").And.NotContain("private body");
        if (evidenceKind == "unsupported") recall.Should().Contain("unsupportedVersion");
        if (evidenceKind == "prepared") recall.Should().Contain("inconsistent");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false, "topics/agent", "versions/.append-journal.json")]
    [InlineData(true, "topics/entity/agent", ".restore-journal.json")]
    [InlineData(true, "memories/agent", ".restore-journal.json")]
    public async Task CurrentPersona_ProtectsEvidenceOnlyCompetingNmpScopes(bool markdown, string evidenceDirectory, string evidenceFile)
    {
        using var scope = new TestHelpers.StoreScope();
        if (markdown) LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "old", "markdown body");
        else await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "current body");
        string directory = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", evidenceDirectory)).FullName;
        string journal = Path.Combine(directory, evidenceFile);
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);
        File.WriteAllText(journal, "{");
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        var tools = new ScriniaMcpTools();
        string recall = await tools.MemoryRecall("/agent/old");
        if (markdown) recall.Should().Contain("markdown body");
        else recall.Should().Contain("RECOVERY_BLOCKED").And.Contain(Path.GetFileName(journal)).And.NotContain("current body");
        (await tools.MemoryForget("/agent/old")).Should().Contain("RECOVERY_BLOCKED").And.Contain(Path.GetFileName(journal));
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Fact]
    public void SharedWorkspaceAdmission_RequiresScopeLocksForPersonaInspection()
    {
        using var scope = new TestHelpers.StoreScope();
        string historical = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", "topics", "agent")).FullName;
        using var lease = new WorkspaceAdmission(scope.WorkspaceDir, null).EnterRead(TimeSpan.FromSeconds(1), default);
        Action inspectForDeletion = () => LegacyPersonaInventory.VerifyNmpRecoveryBeforeDeletion(
            TestHelpers.Store, lease, includeCurrent: false, default);
        inspectForDeletion.Should().Throw<InvalidOperationException>().WithMessage("*exclusive workspace lease*");
        Directory.EnumerateFileSystemEntries(historical).Should().BeEmpty();

        string lockPath = Path.Combine(historical, ".lock");
        using (LegacyPersonaInventory.HoldNmpRecoveryBarrier(TestHelpers.Store, lease, includeCurrent: false, default))
        {
            Action competingWriter = () =>
            {
                using var writer = FileLock.AcquireExclusive(lockPath, TimeSpan.FromMilliseconds(100));
            };
            competingWriter.Should().Throw<FileLockTimeoutException>();
        }
        using var released = FileLock.AcquireExclusive(lockPath, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task HistoricalLayout_RefusesSameNameNmpInDifferentDirectories()
    {
        using var scope = new TestHelpers.StoreScope();
        foreach (string location in new[] { "topics/agent", "topics/Entity/agent" })
        {
            string directory = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", location)).FullName;
            File.WriteAllText(Path.Combine(directory, "old.nmp2"), Scrinia.Core.Encoding.Nmp2ChunkedEncoder.Encode(location));
        }
        var before = LegacyPersonaFixture.Snapshot(scope.WorkspaceDir);
        var tools = new ScriniaMcpTools();
        (await tools.MemoryRecall("/agent/")).Should().Contain("topics/agent/old.nmp2").And.Contain("topics/Entity/agent/old.nmp2");
        (await tools.MemoryRecall("/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT");
        (await tools.MemoryForget("/agent/old")).Should().Contain("LEGACY_PERSONA_CONFLICT");
        LegacyPersonaFixture.Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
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
        string evidence = LegacyPersonaFixture.SeedMarkdownRecovery(scope.WorkspaceDir, evidenceSubject);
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
