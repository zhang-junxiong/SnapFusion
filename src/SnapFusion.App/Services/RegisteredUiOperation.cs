namespace SnapFusion.App.Services;

/// <summary>Publishes the task before invoking code that may run a nested UI message loop.</summary>
internal static class RegisteredUiOperation
{
    internal static Task Start(Action<Task> register, Func<Task> action)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        register(completion.Task);
        _ = CompleteAsync();
        return completion.Task;

        async Task CompleteAsync()
        {
            try { await action(); completion.TrySetResult(); }
            catch (OperationCanceledException error) { completion.TrySetCanceled(error.CancellationToken); }
            catch (Exception error) { completion.TrySetException(error); }
        }
    }
}
