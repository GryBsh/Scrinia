using FluentAssertions;
using Scrinia.Commands;
using Scrinia.Core;
using Scrinia.Core.Migration;

namespace Scrinia.Tests;

[Collection(TrackingPrecedenceCollection.Name)]
public sealed class TrackingMigrateLegacySweepTests
{
    [Fact]
    public async Task TrackingMigration_DoesNotPromoteLegacyPersonas()
    {
        using var scope = new TestHelpers.StoreScope();
        await LegacyPersonaFixture.SeedLegacyAsync(TestHelpers.Store, "old", "legacy body");
        string legacy = Path.Combine(PathRouter.ToStoreDir("local:agent", scope.WorkspaceDir), "old.nmp2");
        byte[] original = File.ReadAllBytes(legacy);
        File.WriteAllText(Path.Combine(scope.WorkspaceDir, ".scrinia", ".gitattributes"),
            LegacyMergeRecognition.ScriniaMetaAttributeLine + "\n");
        string previousDirectory = Environment.CurrentDirectory;
        Environment.CurrentDirectory = scope.WorkspaceDir;
        WorkspaceSetup.OverrideRoot(scope.WorkspaceDir);
        try
        {
            (await new TrackingCliCommands().MigrateLegacy("local")).Should().Be(0);
            File.Exists(legacy).Should().BeTrue();
            File.ReadAllBytes(legacy).Should().Equal(original);
            Directory.Exists(PathRouter.ToFileEntityDir("agent", scope.WorkspaceDir)).Should().BeFalse();
        }
        finally
        {
            Environment.CurrentDirectory = previousDirectory;
            WorkspaceSetup.OverrideRoot(null);
        }
    }
}
