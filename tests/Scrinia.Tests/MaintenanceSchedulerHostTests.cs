using Scrinia.Commands;
using Scrinia.Core;
using Xunit;

namespace Scrinia.Tests;

// The compatibility entry points still maintain a single ambient scheduler.
public sealed class MaintenanceSchedulerHostTests
{
    [Fact]
    public async Task Start_WithFileStore_ReturnsScheduler()
    {
        using var scope = new TestHelpers.StoreScope();
        string root = scope.WorkspaceDir;

        var scheduler = MaintenanceSchedulerHost.StartMaintenanceScheduler(root);

        try
        {
            Assert.NotNull(scheduler);
            Assert.Same(scheduler, MaintenanceSchedulerHost.ActiveMaintenanceScheduler);
        }
        finally { await MaintenanceSchedulerHost.StopMaintenanceSchedulerAsync(); }
    }

    [Fact]
    public void Stop_ClearsActiveScheduler()
    {
        using var scope = new TestHelpers.StoreScope();
        string root = scope.WorkspaceDir;

        var scheduler = MaintenanceSchedulerHost.StartMaintenanceScheduler(root);
        MaintenanceSchedulerHost.StopMaintenanceSchedulerAsync().GetAwaiter().GetResult();

        Assert.NotNull(scheduler);
        Assert.Null(MaintenanceSchedulerHost.ActiveMaintenanceScheduler);
    }
}
