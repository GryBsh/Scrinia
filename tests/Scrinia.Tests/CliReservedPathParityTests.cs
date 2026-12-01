using Scrinia.Core.Embeddings;
using FluentAssertions;
using Scrinia.Commands;
using Scrinia.Mcp;
using Xunit;

namespace Scrinia.Tests;

[Collection(GlobalWorkspaceConfigCollection.Name)]
public sealed class CliReservedPathParityTests
{
    [Theory]
    [InlineData("/skill/control")]
    [InlineData("/notes/control")]
    public async Task RealStoreAndAppendAdapters_PreserveOrdinaryAndSkillAuthoring(string path)
    {
        using var scope = new TestHelpers.StoreScope();
        using var provider = new NullEmbeddingProvider();
        string file = Path.Combine(scope.WorkspaceDir, "input.txt");
        File.WriteAllText(file, "initial body");
        var cli = new ScriniaCommands { RuntimeOverrides = new(Provider: new(provider)) };
        (await cli.Store(path, file, scope.WorkspaceDir, json: true)).Should().Be(0);
        File.WriteAllText(file, "appended body");
        (await cli.Append(path, file, scope.WorkspaceDir, json: true)).Should().Be(0);
        (await new ScriniaMcpTools().MemoryRecall(path)).Should().Contain("initial body").And.Contain("appended body");
    }

    [Fact]
    public async Task RealMcpAndCliCompactAdapters_RefuseReservedPaths()
    {
        using var scope = new TestHelpers.StoreScope();
        string path = "/agent/example";

        string mcp = await new ScriniaMcpTools().MemoryCompact(path);
        int cli = await new ScriniaCommands().Compact(
            path, workspaceRoot: TestHelpers.Store.WorkspaceRoot, json: true);

        mcp.Should().Contain(ErrorCodes.ReservedPathOperationForbidden);
        cli.Should().Be(1);
        TestHelpers.Store.ListScoped(["local"], null)
            .Should().NotContain(entry => entry.Entry.Name.Equals("example", StringComparison.OrdinalIgnoreCase));
    }
}
