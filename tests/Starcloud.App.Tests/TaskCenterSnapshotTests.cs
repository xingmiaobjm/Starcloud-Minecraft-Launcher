using Starcloud.Core.Services;
using Xunit;

namespace Starcloud.App.Tests;

public sealed class TaskCenterSnapshotTests
{
    [Fact]
    public void Snapshot_can_be_enumerated_while_new_tasks_are_registered()
    {
        var service = new TaskCenterService();
        var first = service.Begin("First");
        var snapshot = service.Snapshot();
        using var enumerator = snapshot.GetEnumerator();
        Assert.True(enumerator.MoveNext());
        service.Begin("Second");
        Assert.False(enumerator.MoveNext());
        Assert.Same(first, Assert.Single(snapshot));
        Assert.Equal(2, service.Snapshot().Count);
    }
}
