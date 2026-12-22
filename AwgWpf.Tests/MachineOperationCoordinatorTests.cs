using AwgWpf.Motion;

namespace AwgWpf.Tests;

public sealed class MachineOperationCoordinatorTests
{
    [Fact]
    public async Task OnlyOneTopLevelOwnerCanAcquireAndNestedCallIsAllowed()
    {
        Assert.True(MachineOperationCoordinator.TryAcquire(
            "流程A", MachineOperationKind.Automation, out var root, out var error), error);

        try
        {
            Assert.True(MachineOperationCoordinator.TryAcquire(
                "嵌套步骤", MachineOperationKind.Automation, out var nested, out error), error);
            nested!.Dispose();

            Assert.True(MachineOperationCoordinator.IsMotionAllowed(out _));

            Task<(bool Acquired, bool MotionAllowed, string Error)> competingCall;
            using (ExecutionContext.SuppressFlow())
            {
                competingCall = Task.Run(() =>
                {
                    var acquired = MachineOperationCoordinator.TryAcquire(
                        "流程B", MachineOperationKind.Automation, out var other, out var why);
                    other?.Dispose();
                    return (acquired, MachineOperationCoordinator.IsMotionAllowed(out _), why);
                });
            }

            var result = await competingCall;
            Assert.False(result.Acquired);
            Assert.False(result.MotionAllowed);
            Assert.Contains("流程A", result.Error);
        }
        finally
        {
            root!.Dispose();
        }

        Assert.False(MachineOperationCoordinator.IsBusy);
        Assert.True(MachineOperationCoordinator.IsMotionAllowed(out _));
    }

    [Fact]
    public async Task DisposedLeaseReleasesMachineForNextOwner()
    {
        Assert.True(MachineOperationCoordinator.TryAcquire(
            "回零", MachineOperationKind.Homing, out var lease, out var error), error);
        lease!.Dispose();

        Task<bool> next;
        using (ExecutionContext.SuppressFlow())
            next = Task.Run(() =>
            {
                var ok = MachineOperationCoordinator.TryAcquire(
                    "新流程", MachineOperationKind.Automation, out var acquired, out _);
                acquired?.Dispose();
                return ok && acquired is not null;
            });

        Assert.True(await next);
    }
}
