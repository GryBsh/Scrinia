using FluentAssertions;
using Scrinia.Mcp.SharedContracts;

namespace Scrinia.Tests.Shared;

public sealed class SharedErrorPrecedenceTests
{
    [Fact]
    public async Task PersonaRetirement_PreservesValidationPrivacyAndFileRecovery()
    {
        using var fixture = new SharedOperationFixture();
        const string sentinel = "/agent/private-sentinel";
        (await fixture.Tools.Remember("private-base", sentinel, [], "scope")).Should().Contain("INVALID_PARAMETER").And.NotContain("private");
        (await fixture.Tools.Remember("private-base", sentinel, ["body"], "scope")).Should().Contain("SHARED_BASE_NOT_ENABLED").And.NotContain("private");
        (await fixture.Tools.Remember("team", "/agent/", ["body"], "scope")).Should().Contain("MALFORMED_ADDRESS");
        LegacyPersonaFixture.SeedMarkdownRecovery(fixture.BaseRoot, "private-sentinel");
        var before = PersonaRetirementTests.Snapshot(fixture.BaseRoot);
        (await fixture.Tools.Append("team", sentinel, "new")).Should().Contain("SHARED_BASE_UNAVAILABLE").And.NotContain("private");
        PersonaRetirementTests.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PersonaRetirement_PreservesBlockedBundleEvidence(bool warm)
    {
        using var fixture = new SharedOperationFixture();
        if (warm) (await fixture.Tools.List("team")).Should().Contain("status: success");
        File.WriteAllText(Path.Combine(fixture.BaseRoot, ".scrinia", ".bundle-restore-journal.json"), "{");
        var before = PersonaRetirementTests.Snapshot(fixture.BaseRoot);
        string result = await fixture.Tools.Remember("team", "/agent/private-sentinel", ["secret"], "scope");
        result.Should().Contain("SHARED_BASE_UNAVAILABLE").And.Contain("mutation: none")
            .And.NotContain("private-sentinel").And.NotContain(fixture.BaseRoot);
        PersonaRetirementTests.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task PersonaLink_InspectsRetainedRecoveryAtTheSkillEndpoint()
    {
        using var fixture = new SharedOperationFixture();
        (await fixture.Tools.Remember("team", "/skill/peer", ["peer"], "skill")).Should().Contain("mutation: applied");
        string directory = Path.Combine(fixture.BaseRoot, ".scrinia", "skills");
        File.WriteAllText(Path.Combine(directory, $".file-entity-{Guid.NewGuid():N}.recovery"), "{");
        var before = PersonaRetirementTests.Snapshot(fixture.BaseRoot);
        (await fixture.Tools.Link("team", "/agent/private-sentinel", "/skill/peer")).Should()
            .Contain("SHARED_BASE_UNAVAILABLE").And.Contain("mutation: none").And.NotContain("private-sentinel");
        PersonaRetirementTests.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Fact]
    public async Task PersonaRetirement_RequiresFreshGenerationBeforeOperationPolicy()
    {
        using var fixture = new SharedOperationFixture();
        (await fixture.Tools.Remember("team", "/note", ["original"], "control")).Should().Contain("mutation: applied");
        File.WriteAllText(Path.Combine(fixture.BaseRoot, ".scrinia", "memories", "note.nmp2"), "external");
        var before = PersonaRetirementTests.Snapshot(fixture.BaseRoot);
        var response = await fixture.Tools.Link("team", "/note", "/agent/private-sentinel");
        response.Should().Contain("SHARED_BASE_STALE").And.Contain("mutation: none").And.NotContain("private-sentinel");
        PersonaRetirementTests.Snapshot(fixture.BaseRoot).Should().BeEquivalentTo(before);
    }

    [Fact]
    public void Applies_validation_stages_in_the_fixed_contract_order()
    {
        SharedValidationStageOrder.All.Should().Equal(
            SharedValidationStage.Parameter,
            SharedValidationStage.BaseSyntax,
            SharedValidationStage.EnabledMembership,
            SharedValidationStage.Registry,
            SharedValidationStage.GitRoot,
            SharedValidationStage.LogicalPath,
            SharedValidationStage.TrackingBlock,
            SharedValidationStage.Availability,
            SharedValidationStage.Freshness,
            SharedValidationStage.Operation,
            SharedValidationStage.Storage);
    }

    [Fact]
    public void Rejects_disabled_base_without_echoing_private_identity()
    {
        SharedEnvelope envelope = SharedEnvelope.ForValidationFailure(SharedValidationStage.EnabledMembership, "private-name");

        envelope.Base.Should().BeNull();
        envelope.ToYaml().Should().NotContain("private-name");
        envelope.ToYaml().Should().Contain("errorCode: SHARED_BASE_NOT_ENABLED");
    }

    [Fact]
    public void Echoes_base_only_after_membership_and_uses_mutation_certainty()
    {
        SharedEnvelope envelope = SharedEnvelope.ForValidatedBase("team", "DURABLE_WRITE_FAILED", "The durable write outcome could not be verified.", MutationCertainty.Unknown);

        envelope.Base.Should().Be("team");
        envelope.ToYaml().Should().Contain("base: team").And.Contain("mutation: unknown");
    }
}
