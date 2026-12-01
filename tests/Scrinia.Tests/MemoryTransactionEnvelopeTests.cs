using System.Runtime.CompilerServices;
using Scrinia.Core;
using Scrinia.Core.Models;
using Scrinia.Mcp;
using Scrinia.Tests.Golden;
using Xunit;

namespace Scrinia.Tests;

public class MemoryTransactionEnvelopeTests
{
    [Theory]
    [InlineData("created")]
    [InlineData("replaced")]
    [InlineData("recovery-required")]
    public async Task Remember_EnvelopeMatchesGolden(string outcomeTag)
    {
        McpResponse response = await RememberEnvelopeFixture.RenderAsync(outcomeTag);

        AssertEnvelopeMatchesGolden(response, $"remember-{outcomeTag}.yaml");
    }

    [Fact]
    public async Task Remember_WarningEnvelopePreservesRecovery()
    {
        (McpResponse response, string? expectedOperationId) =
            await RememberEnvelopeFixture.DriveSuccessWithWarningAsync();

        Assert.Equal("success_with_warning", response.Status);
        Assert.NotNull(expectedOperationId);
        Assert.Equal(expectedOperationId, response.OperationId);
        AssertEnvelopeMatchesGolden(response, "remember-success-with-warning.yaml");
    }

    [Fact]
    public async Task Compact_WarningEnvelopePreservesRecovery()
    {
        (McpResponse response, string? expectedOperationId) =
            await CompactEnvelopeFixture.DriveSuccessWithWarningAsync();

        Assert.Equal("success_with_warning", response.Status);
        Assert.NotNull(expectedOperationId);
        Assert.Equal(expectedOperationId, response.OperationId);
        AssertEnvelopeMatchesGolden(response, "compact-success-with-warning.yaml");
    }

    [Theory]
    [InlineData("created")]
    [InlineData("success-with-warning")]
    [InlineData("recovery-required")]
    public async Task Sidecar_EnvelopeMatchesGolden(string outcomeTag)
    {
        McpResponse response = await SidecarEnvelopeFixture.RenderAsync(outcomeTag);

        AssertEnvelopeMatchesGolden(response, $"sidecar-{outcomeTag}.yaml");
    }

    private static void AssertEnvelopeMatchesGolden(
        McpResponse response, string filename, [CallerFilePath] string thisFile = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(thisFile)!, "Golden", filename);
        string expected = GoldenNormalizer.Normalize(File.ReadAllText(path));
        string actual = GoldenNormalizer.Normalize(response.ToYaml());

        Assert.Equal(expected, actual);
    }
}

/// <summary>Drives the compact warning envelope by injecting a post-commit archive cleanup failure.</summary>
internal static class CompactEnvelopeFixture
{
    public static async Task<(McpResponse Response, string? OperationId)> DriveSuccessWithWarningAsync()
    {
        using var scope = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        await tools.Remember(["old one", "old two"], MemoryAddress.Parse("/b1/compact-warning"));

        string? operationId = null;
        var prior = FileMemoryStore.WholeMemoryFaultInjector;
        FileMemoryStore.WholeMemoryFaultInjector = (point, id) =>
        {
            if (point != WholeMemoryFaultPoint.ArchiveCleanup || operationId is not null)
                return null;

            operationId = id;
            return new IOException("injected archive cleanup failure");
        };
        try
        {
            McpResponse response = await tools.Compact(MemoryAddress.Parse("/b1/compact-warning"));
            return (response, operationId);
        }
        finally
        {
            FileMemoryStore.WholeMemoryFaultInjector = prior;
        }
    }
}

/// <summary>
/// Drives the live <c>SkillCreate</c> sidecar facade through the three file-entity outcomes so their
/// golden envelopes can be captured and pinned. Mirrors the whole-memory fault seam exactly as
/// <c>RememberEnvelopeFixture</c> and the file-entity coordinator model it: <c>Created</c> is a fresh
/// write, <c>SuccessWithWarning</c> is an <c>EvidenceCleanup</c> prune failure on a rewrite (the
/// existing sidecar must be present first so <c>oldMeta.Existed</c> promotes the commit to a warning),
/// and <c>RecoveryRequired</c> is a rollback that cannot be proved (VerificationRead + RollbackWrite
/// inject). No new fault logic is invented here — the seam is reused.
/// </summary>
internal static class SidecarEnvelopeFixture
{
    private const string SkillScaffold = "researcher";

    public static async Task<McpResponse> RenderAsync(string outcomeTag)
    {
        B0FaultSeam.ClearFaults();
        switch (outcomeTag)
        {
            case "created":
                return await DriveSkillCreateAsync("sidecarcreated");
            case "success-with-warning":
                return await DriveSuccessWithWarningSkillCreateAsync();
            case "recovery-required":
                return await DriveRecoveryRequiredSkillCreateAsync();
            default:
                throw new ArgumentOutOfRangeException(
                    nameof(outcomeTag), outcomeTag, "Unknown sidecar envelope outcome tag.");
        }
    }

    private static async Task<McpResponse> DriveSkillCreateAsync(string name)
    {
        using var scope = new TestHelpers.StoreScope();
        return await ScriniaMcpTools.SkillCreate(name, SkillScaffold);
    }

    private static async Task<McpResponse> DriveSuccessWithWarningSkillCreateAsync()
    {
        using var scope = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        // Establish the sidecar so the rewrite's oldMeta.Existed is true.
        await ScriniaMcpTools.SkillCreate("sidecarwarning", SkillScaffold);
        // Post-commit recovery-evidence cleanup fails: the commit still lands, but the facade renders
        // it as success_with_warning. The tag must match the coordinator's point.ToString() seam.
        B0FaultSeam.FailOnceAt(B0FaultSeam.FaultPhase.FileEntityEvidenceCleanup, "EvidenceCleanup");
        return await ScriniaMcpTools.SkillCreate("sidecarwarning", SkillScaffold);
    }

    private static async Task<McpResponse> DriveRecoveryRequiredSkillCreateAsync()
    {
        using var scope = new TestHelpers.StoreScope();
        var tools = new ScriniaMcpTools();
        B0FaultSeam.FailOnceAt(B0FaultSeam.FaultPhase.FileEntityVerificationRead, "VerificationRead");
        B0FaultSeam.FailOnceAt(B0FaultSeam.FaultPhase.FileEntityRollbackWrite, "RollbackWrite");
        return await ScriniaMcpTools.SkillCreate("sidecarrecovery", SkillScaffold);
    }
}
