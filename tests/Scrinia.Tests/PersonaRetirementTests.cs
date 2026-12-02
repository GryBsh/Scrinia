using FluentAssertions;
using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Embeddings;
using Scrinia.Core.Models;
using Scrinia.Core.Bundles;
using System.Security.Cryptography;
using Scrinia.Mcp;
using Scrinia.Tests.Shared;

namespace Scrinia.Tests;

[Collection(GlobalWorkspaceConfigCollection.Name)]
public sealed class PersonaRetirementTests
{
    private const string Message = "Stored-agent authoring is retired. Put assistant instructions in your harness configuration, reusable procedures in /skill/, and facts in ordinary memory paths.";

    [Theory]
    [InlineData("agent")]
    [InlineData("ag..ent")]
    public async Task EquivalentPersonaPathsShareInventoryConflictAndCompactRefusal(string topic)
    {
        using var scope = new TestHelpers.StoreScope();
        string path = $"/{topic}/name";
        await TestHelpers.Store.StoreAsync(MemoryWrite.Create(MemoryAddress.Parse("/agent/name"), "local:agent", ["one", "two"]));
        LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "name", "markdown body");
        var before = Snapshot(scope.WorkspaceDir);
        var tools = new ScriniaMcpTools();
        (await tools.MemoryRecall(path)).Should().Contain("markdown body").And.Contain("legacy representation");
        (await tools.MemoryRecall($"/{topic}/")).Should().Contain(".md").And.Contain(".nmp2").And.Contain("conflict");
        (await tools.MemoryCompact(path)).Should().Contain(ErrorCodes.ReservedPathOperationForbidden);
        (await tools.MemoryForget(path)).Should().Contain("LEGACY_PERSONA_CONFLICT");
        var cli = new ScriniaCommands();
        using var output = new StringWriter();
        var previous = Console.Out;
        try
        {
            Console.SetOut(output);
            await cli.Show(path, scope.WorkspaceDir, json: true);
            (await cli.Compact(path, workspaceRoot: scope.WorkspaceDir, json: true)).Should().Be(1);
            (await cli.Forget(path, scope.WorkspaceDir, json: true)).Should().Be(1);
        }
        finally { Console.SetOut(previous); }
        output.ToString().Should().Contain("markdown body").And.Contain(ErrorCodes.ReservedPathOperationForbidden).And.Contain("LEGACY_PERSONA_CONFLICT");
        Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData("/agent/name")]
    [InlineData("/ag..ent/name")]
    public void PersonaDispatchUsesStorageIdentity(string path) =>
        ReservedPathDispatcher.Classify(MemoryAddress.Parse(path)).Should().Be(ReservedPathKind.Agent);

    [Theory]
    [InlineData("remember", "/ag..ent/name", null)]
    [InlineData("replace", "/AG..ENT/name", null)]
    [InlineData("internal-store", "/ag..ent/name", null)]
    [InlineData("internal-append", "/ag..ent/name", null)]
    [InlineData("cli-store", "ag..ent/name", null)]
    [InlineData("cli-append", "ag..ent/name", null)]
    [InlineData("link", "/ag..ent/name", "/notes/peer")]
    [InlineData("link", "/notes/peer", "/ag..ent/name")]
    [InlineData("remember", "agent/name", null)]
    [InlineData("remember", "/agent/name", null)]
    [InlineData("replace", "/AGENT/name", null)]
    [InlineData("internal-store", "/AGENT/name", null)]
    [InlineData("internal-append", "/agent/name", null)]
    [InlineData("link", "/agent/name", "/missing")]
    [InlineData("link", "/notes/peer", "/AGENT/name")]
    [InlineData("cli-store", "agent/name", null)]
    [InlineData("cli-append", "AGENT/name", null)]
    [InlineData("cli-link", "/agent/name", "/notes/peer")]
    [InlineData("cli-link", "/missing", "AGENT/name")]
    public async Task AuthoringMatrix_RejectsWithoutMutation(string operation, string path, string? destination)
    {
        using var scope = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        (await tools.MemoryRemember("/notes/peer", ["peer"], "peer")).Should().Contain("status: success");
        if (path.Contains("..") || destination?.Contains("..") == true)
            await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "name", "existing NMP");
        if (operation is "replace" or "link" or "cli-link")
            LegacyPersonaFixture.SeedMarkdown(scope.WorkspaceDir, "name", "existing");
        var sink = new CountingSink();
        MemoryEventSinkContext.Current = sink;
        using var publication = new PublicationProbe();
        var before = Snapshot(scope.WorkspaceDir);
        string response = operation switch
        {
            "remember" => await tools.MemoryRemember(path, ["body"], "persona"),
            "replace" => await tools.MemoryRemember(path, ["body"], "persona", replace: true),
            "internal-store" => (await tools.Remember(["body"], MemoryAddress.Parse(path))).ToYaml(),
            "internal-append" => (await tools.AppendChunks(["body"], MemoryAddress.Parse(path))).ToYaml(),
            "link" => await tools.MemoryLink(path, destination!),
            _ => await RunCli(scope.WorkspaceDir, operation, path, destination, sink)
        };
        response.Should().Contain(ErrorCodes.ReservedPathOperationForbidden).And.Contain(Message);
        Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
        sink.Calls.Should().Be(0);
        publication.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("remember", "/ag..ent/name", null)]
    [InlineData("replace", "/ag..ent/name", null)]
    [InlineData("append", "/ag..ent/name", null)]
    [InlineData("link", "/ag..ent/name", "/missing")]
    [InlineData("link", "/missing", "/ag..ent/name")]
    [InlineData("remember", "/agent/name", null)]
    [InlineData("replace", "/AGENT/name", null)]
    [InlineData("append", "/agent/name", null)]
    [InlineData("link", "/agent/name", "/missing")]
    [InlineData("link", "/missing", "/AGENT/name")]
    public async Task SharedAuthoringMatrix_RejectsWithoutMutation(string operation, string path, string? destination)
    {
        using var fixture = new SharedOperationFixture();
        if (path.Contains("..") || destination?.Contains("..") == true)
        {
            using var store = FileMemoryStore.CreateShared(fixture.BaseRoot);
            await LegacyPersonaFixture.SeedLegacyAsync(store, "name", "existing NMP");
        }
        LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "name", "legacy");
        (await fixture.Tools.Remember("team", "/skill/control", ["control"], "control")).Should().Contain("mutation: applied");
        using var publication = new PublicationProbe();
        var before = Snapshot(fixture.BaseRoot);
        var response = operation switch
        {
            "link" => await fixture.Tools.Link("team", path, destination!),
            "append" => await fixture.Tools.Append("team", path, "extra"),
            _ => await fixture.Tools.Remember("team", path, ["new"], "persona", replace: operation == "replace")
        };
        response.Should().Contain(ErrorCodes.ReservedPathOperationForbidden).And.Contain(Message).And.Contain("mutation: none");
        Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
        publication.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("/agent/name", true)]
    [InlineData("/ag..ent/name", false)]
    public async Task SharedCompactRefusesPersona(string path, bool markdown)
    {
        using var fixture = new SharedOperationFixture();
        if (markdown) LegacyPersonaFixture.SeedMarkdown(fixture.BaseRoot, "name", "body");
        else
        {
            using var store = FileMemoryStore.CreateShared(fixture.BaseRoot);
            await LegacyPersonaFixture.SeedLegacyAsync(store, "name", "existing NMP");
        }
        var before = Snapshot(fixture.BaseRoot);
        (await fixture.Tools.Compact("team", path)).Should().Contain(ErrorCodes.ReservedPathOperationForbidden).And.Contain("mutation: none");
        Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task JournalAloneProtectsPersona(bool forget)
    {
        using var scope = new TestHelpers.StoreScope();
        string journal = LegacyPersonaFixture.SeedMarkdownRecovery(scope.WorkspaceDir, "corrupt");
        var tools = new ScriniaMcpTools();
        string result = forget ? await tools.MemoryForget("/agent/name") : await tools.MemoryRecall("/agent/name");
        result.Should().Contain("RECOVERY").And.NotContain("NOT_FOUND");
        File.ReadAllText(journal).Should().Be("{");
    }

    [Theory]
    [InlineData("store")]
    [InlineData("append")]
    [InlineData("link")]
    [InlineData("compact")]
    [InlineData("forget")]
    public async Task CliConfigurationErrorPrecedesInvalidAddress(string verb)
    {
        using var scope = new TestHelpers.StoreScope();
        using var provider = new AvailableProvider();
        var cli = new ScriniaCommands { RuntimeOverrides = new(Provider: new(provider)) };
        string root = scope.WorkspaceDir;
        Task<int> Run() => verb switch
        {
            "store" => cli.Store("/bad/", workspaceRoot: root, json: true),
            "append" => cli.Append("/bad/", workspaceRoot: root, json: true),
            "link" => cli.Link("/valid", "/bad/", workspaceRoot: root, json: true),
            "compact" => cli.Compact("/bad/", workspaceRoot: root, json: true),
            _ => cli.Forget("/bad/", root, json: true)
        };
        string config = Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".scrinia")).FullName, "config.json");
        File.WriteAllText(config, "{");
        Core.Configuration.WorkspaceConfig.InvalidateCache(root);
        await Assert.ThrowsAsync<Core.Configuration.ScriniaConfigurationException>(Run);
        File.WriteAllText(config, "{}");
        Core.Configuration.WorkspaceConfig.InvalidateCache(root);
        (await Run()).Should().Be(1);
        provider.Checks.Should().Be(0);
    }

    [Fact]
    public async Task LongPersonaResourceReturnsFullHistoricalBody()
    {
        using var scope = new TestHelpers.StoreScope();
        string dir = Directory.CreateDirectory(Path.Combine(scope.WorkspaceDir, ".scrinia", "topics", "agent")).FullName;
        string body = new string('a', 20000) + " END Ω";
        string file = Path.Combine(dir, "long.nmp2");
        File.WriteAllText(file, Core.Encoding.Nmp2ChunkedEncoder.Encode(body));
        byte[] before = File.ReadAllBytes(file);
        await using var runtime = await Services.WorkspaceRuntimeFactory.OpenAsync(scope.WorkspaceDir, new(false));
        var resource = new WorkspaceMemoryResources(runtime.Services);
        string text = await resource.ReadMemory("/ag..ent/long");
        Assert.Equal(LegacyPersonaInventory.Retired + "\n\n" + body, text);
        (await new ScriniaMcpTools().MemoryRecall("/agent/long")).Should().NotContain(" END Ω").And.Contain("truncated");
        Assert.Equal(before, File.ReadAllBytes(file));
    }

    [Fact]
    public async Task HistoricalResourceAndEmbeddingStartupPreservePersonaCarriers()
    {
        using var scope = new TestHelpers.StoreScope();
        string root = scope.WorkspaceDir;
        string historical = Directory.CreateDirectory(Path.Combine(root, ".scrinia", "topics", "agent")).FullName;
        foreach (var name in new[] { "single", "overlap" })
        {
            File.WriteAllText(Path.Combine(historical, name + ".nmp2"), Core.Encoding.Nmp2ChunkedEncoder.Encode("old " + name));
            File.WriteAllText(Path.Combine(historical, name + ".meta.json"), "{}");
        }
        File.WriteAllText(Path.Combine(historical, "index.json"), "{}");
        LegacyPersonaFixture.SeedMarkdown(root, "overlap", "markdown wins");
        var before = LegacyPersonaFixture.Snapshot(root);
        using var provider = new AvailableProvider();
        await using var runtime = await Services.WorkspaceRuntimeFactory.OpenAsync(root, new(), new(Provider: new(provider)));
        var resource = new WorkspaceMemoryResources(runtime.Services);
        (await resource.ReadMemory("/ag..ent/single")).Should().Contain("retired").And.EndWith("old single");
        (await resource.ReadMemory("/agent/overlap")).Should().Contain("legacy representation").And.EndWith("markdown wins");
        provider.Checks.Should().BeGreaterThan(0);
        foreach (var (relative, bytes) in before) File.ReadAllBytes(Path.Combine(root, ".scrinia", relative)).Should().Equal(bytes);
        Directory.Exists(Path.Combine(root, ".scrinia", "memories", "agent")).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbsentPersonaPreparedDeleteRecoversBeforeSelection(bool forget)
    {
        using var scope = new TestHelpers.StoreScope();
        string root = scope.WorkspaceDir;
        string dir = Directory.CreateDirectory(PathRouter.ToFileEntityDir("agent", root)).FullName;
        string body = Path.Combine(dir, "single.md");
        string meta = Path.ChangeExtension(body, ".meta.json");
        string id = Guid.NewGuid().ToString("N");
        string journal = Path.Combine(dir, $".file-entity-{id}.recovery");
        var mutation = new FileEntityMutation("agent", "single", body, meta, Path.Combine(dir, "versions"), [], [], true, true);
        var envelope = new FileEntityTransactionCoordinator(root).CreateEnvelope(mutation,
            RawMemberSnapshot.Capture(body, true, "before"u8.ToArray()), RawMemberSnapshot.Capture(meta, true, "{}"u8.ToArray()),
            id, journal, null, null);
        File.WriteAllBytes(journal, RecoveryEnvelopeCodec.Serialize(envelope));
        var tools = new ScriniaMcpTools();
        if (forget) (await tools.MemoryForget("/agent/single")).Should().Contain("forgotten");
        else (await tools.MemoryRecall("/agent/single")).Should().Contain("before");
        File.Exists(body).Should().Be(!forget);
        File.Exists(meta).Should().Be(!forget);
        File.Exists(journal).Should().BeFalse();
    }

    [Fact]
    public async Task Retirement_PreservesSyntaxPrivacyAndRecoveryPrecedence()
    {
        using var scope = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        var sink = new CountingSink();
        MemoryEventSinkContext.Current = sink;
        (await tools.MemoryRemember("/agent/", ["value"], "scope")).Should().Contain("MALFORMED_ADDRESS");
        (await tools.MemoryRemember("/agent", ["value"], "scope")).Should().Contain("INVALID_PARAMETER");
        (await tools.MemoryRemember("/agent/nested/name", ["value"], "scope")).Should().Contain("INVALID_PARAMETER");
        (await tools.MemoryRemember("/agent/name", [], "scope")).Should().Contain("INVALID_PARAMETER");
        LegacyPersonaFixture.SeedMarkdownRecovery(scope.WorkspaceDir, "name");
        var before = Snapshot(scope.WorkspaceDir);
        (await tools.MemoryRemember("/agent/name", ["value"], "scope")).Should().Contain("RECOVERY").And.NotContain(Message);
        (await tools.MemoryLink("/missing", "/agent/name")).Should().Contain("RECOVERY").And.NotContain(Message);
        Snapshot(scope.WorkspaceDir).Should().BeEquivalentTo(before);
        File.WriteAllText(Path.Combine(scope.WorkspaceDir, ".scrinia", ".bundle-restore-journal.json"), "{");
        (await tools.MemoryRemember("/agent/name", ["value"], "scope")).Should().Contain("RECOVERY").And.NotContain(Message);
        sink.Calls.Should().Be(0);

    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RefusedAuthoringAllowsValidatedBundleRecovery(bool shared, bool warm)
    {
        using var scope = new TestHelpers.StoreScope();
        using var fixture = new SharedOperationFixture();
        string root = shared ? fixture.BaseRoot : scope.WorkspaceDir;
        if (warm) (await fixture.Tools.List("team")).Should().Contain("status: success");

        var member = new BundleJournalMember(".scrinia/memories/probe.nmp2", "memory-body", false, null,
            null, true, Convert.ToHexStringLower(SHA256.HashData("prior publication"u8)));
        var memories = Directory.CreateDirectory(Path.Combine(root, ".scrinia", "memories")).FullName;
        var before = Snapshot(root);
        File.WriteAllBytes(Path.Combine(memories, "probe.nmp2"), "prior publication"u8.ToArray());
        var journal = BundleRestoreJournalCodec.CreatePrepared("pending", root, [member], BundleReadLimits.Default);
        File.WriteAllBytes(Path.Combine(root, ".scrinia", ".bundle-restore-journal.json"),
            BundleRestoreJournalCodec.SerializeValidated(journal, root, BundleReadLimits.Default));
        var sink = new CountingSink();
        MemoryEventSinkContext.Current = sink;
        string response = shared ? await fixture.Tools.Remember("team", "/agent/name", ["new"], "scope")
            : await new ScriniaMcpTools().MemoryRemember("/agent/name", ["new"], "scope");
        response.Should().Contain(ErrorCodes.ReservedPathOperationForbidden).And.Contain(Message);
        sink.Calls.Should().Be(0);
        Snapshot(root).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RefusedAuthoringPreservesRetainedNmpRecovery(bool shared)
    {
        using var scope = new TestHelpers.StoreScope();
        using var fixture = new SharedOperationFixture();
        if (shared) (await fixture.Tools.List("team")).Should().Contain("status: success");
        string root = shared ? fixture.BaseRoot : scope.WorkspaceDir;
        string directory = Directory.CreateDirectory(Path.Combine(root, ".scrinia", "memories", "agent")).FullName;
        File.WriteAllText(Path.Combine(directory, ".restore-journal.json"), "{");
        var before = Snapshot(root);
        string response = shared ? await fixture.Tools.Append("team", "/agent/name", "new")
            : (await new ScriniaMcpTools().AppendChunks(["new"], MemoryAddress.Parse("/agent/name"))).ToYaml();
        response.Should().Contain(shared ? "SHARED_BASE_UNAVAILABLE" : "RECOVERY").And.NotContain(Message);
        Snapshot(root).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RetiredLinkPreservesRecoveryAtOrdinaryPeer(bool shared, bool ordinaryFirst)
    {
        using var scope = new TestHelpers.StoreScope();
        using var fixture = new SharedOperationFixture();
        string root = shared ? fixture.BaseRoot : scope.WorkspaceDir;
        LegacyPersonaFixture.SeedMarkdown(root, "private-sentinel", "legacy");
        const string peer = "/notes/peer";
        var tools = new ScriniaMcpTools();
        string seeded = shared ? await fixture.Tools.Remember("team", peer, ["peer"], "peer")
            : await tools.MemoryRemember(peer, ["peer"], "peer");
        seeded.Should().Contain("status: success");
        string journal = Path.Combine(root, ".scrinia", "memories", "notes", ".restore-journal.json");
        File.WriteAllText(journal, "{");
        var before = Snapshot(root);
        var sink = new CountingSink();
        MemoryEventSinkContext.Current = sink;
        using var writes = new PublicationProbe();
        const string persona = "/agent/private-sentinel";
        var (first, second) = ordinaryFirst ? (peer, persona) : (persona, peer);
        string response = shared ? await fixture.Tools.Link("team", first, second) : await tools.MemoryLink(first, second);
        response.Should().Contain(shared ? "SHARED_BASE_UNAVAILABLE" : "RECOVERY_BLOCKED").And.NotContain(Message);
        if (shared) response.Should().Contain("mutation: none").And.NotContain("private-sentinel").And.NotContain(root);
        else response.Should().Contain("local:notes");
        Snapshot(root).Should().BeEquivalentTo(before);
        sink.Calls.Should().Be(0);
        writes.Calls.Should().Be(0);
    }

    internal static string[] Snapshot(string root)
    {
        string directory = Path.Combine(root, ".scrinia");
        return Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
            .Where(entry => !entry.EndsWith(".lock", StringComparison.Ordinal))
            .Select(entry => Path.GetRelativePath(directory, entry) + (Directory.Exists(entry)
                ? "/" : "=" + Convert.ToBase64String(File.ReadAllBytes(entry))))
            .Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<string> RunCli(string root, string operation, string path, string? destination, IMemoryEventSink sink)
    {
        string file = Path.Combine(root, "input.txt");
        File.WriteAllText(file, "body");
        using var offline = new AvailableProvider();
        var cli = new ScriniaCommands { RuntimeOverrides = new(Provider: new(offline), EventSink: new(sink)) };
        using var output = new StringWriter();
        TextWriter previous = Console.Out;
        try
        {
            Console.SetOut(output);
            int exit = operation switch
            {
                "cli-store" => await cli.Store(path, file, root, json: true),
                "cli-append" => await cli.Append(path, file, root, json: true),
                "cli-link" => await cli.Link(path, destination!, workspaceRoot: root, json: true),
                _ => throw new ArgumentOutOfRangeException(nameof(operation))
            };
            exit.Should().Be(1);
            offline.Checks.Should().Be(0);
            offline.Calls.Should().Be(0);
            return output.ToString();
        }
        finally { Console.SetOut(previous); }
    }

    private sealed class AvailableProvider : IEmbeddingProvider
    {
        public int Calls { get; private set; }
        public int Checks { get; private set; }
        public bool IsAvailable { get { Checks++; return true; } }
        public int Dimensions => 2;
        public string Signature => "constant-test";
        public Task<float[]?> EmbedAsync(string text, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult<float[]?>([1f, 0f]);
        }
        public void Dispose() { }
    }

    private sealed class PublicationProbe : IDisposable
    {
        private readonly Func<DurableWritePhase, string, Exception?>? _previous = DurableFile.FailureInjector;
        internal int Calls { get; private set; }

        internal PublicationProbe()
        {
            DurableFile.FailureInjector = (phase, path) =>
            {
                Calls++;
                return _previous?.Invoke(phase, path);
            };
        }

        public void Dispose() => DurableFile.FailureInjector = _previous;
    }

    private sealed class CountingSink : IMemoryEventSink
    {
        internal int Calls { get; private set; }
        private Task Count() { Calls++; return Task.CompletedTask; }
        public Task OnStoredAsync(MemoryAddress address, string[] content, IPluginStore store, CancellationToken ct) => Count();
        public Task OnAppendedAsync(MemoryAddress address, string content, IPluginStore store, CancellationToken ct) => Count();
        public Task OnForgottenAsync(MemoryAddress address, bool wasDeleted, IPluginStore store, CancellationToken ct) => Count();
    }
}
