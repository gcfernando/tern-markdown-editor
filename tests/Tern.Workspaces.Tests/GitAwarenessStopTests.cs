using System.ComponentModel;

namespace Tern.Workspaces.Tests;

public sealed class GitAwarenessStopTests
{
    [Theory]
    [InlineData(nameof(InvalidOperationException))]
    [InlineData(nameof(Win32Exception))]
    [InlineData(nameof(AggregateException))]
    public void Git_exiting_during_the_kill_does_not_replace_the_real_result(string errorType)
    {
        Exception race = errorType switch
        {
            nameof(InvalidOperationException) => new InvalidOperationException("Synthetic: the process already exited."),
            nameof(Win32Exception) => new Win32Exception(5),
            nameof(AggregateException) => new AggregateException(new Win32Exception(5)),
            _ => throw new ArgumentOutOfRangeException(nameof(errorType))
        };
        var attempts = 0;
        GitAwareness.StopIfRunning(() => false, () => { attempts++; throw race; });
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Exit_check_failure_is_treated_as_already_stopped()
    {
        var attempts = 0;
        GitAwareness.StopIfRunning(() => throw new InvalidOperationException("Synthetic: no process."), () => attempts++);
        Assert.Equal(0, attempts);
    }

    [Fact]
    public void Finished_git_is_not_killed_and_running_git_is()
    {
        var attempts = 0;
        GitAwareness.StopIfRunning(() => true, () => attempts++);
        Assert.Equal(0, attempts);
        GitAwareness.StopIfRunning(() => false, () => attempts++);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public void Unrelated_failures_are_not_hidden() =>
        Assert.Throws<NotSupportedException>(() => GitAwareness.StopIfRunning(() => false, () => throw new NotSupportedException()));
}
