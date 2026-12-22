using AwgWpf.ViewModels;

namespace AwgWpf.Tests;

public sealed class AsyncRelayCommandTests
{
    [Fact]
    public async Task ExecuteDisablesReentrancyUntilTaskCompletes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        var command = new AsyncRelayCommand(async () =>
        {
            Interlocked.Increment(ref runs);
            await gate.Task;
        });

        command.Execute(null);
        command.Execute(null);

        Assert.False(command.CanExecute(null));
        Assert.Equal(1, Volatile.Read(ref runs));

        gate.SetResult();
        var deadline = DateTime.UtcNow.AddSeconds(2);
        while (!command.CanExecute(null) && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        Assert.True(command.CanExecute(null));
        Assert.Equal(1, Volatile.Read(ref runs));
    }
}
