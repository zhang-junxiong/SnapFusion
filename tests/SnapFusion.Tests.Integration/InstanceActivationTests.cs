using System.IO.Pipes;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class InstanceActivationTests
{
    [Fact]
    public async Task ValidFixedCommandActivatesAndUnknownCommandDoesNot()
    {
        string name=Name();int calls=0;using var server=new InstanceActivation(name,()=>{Interlocked.Increment(ref calls);return Task.CompletedTask;});
        using(var invalid=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly))
        {
            await invalid.ConnectAsync(2000,TestContext.Current.CancellationToken);await invalid.WriteAsync(new byte[]{99},TestContext.Current.CancellationToken);
            byte[] response=new byte[1];await invalid.ReadExactlyAsync(response,TestContext.Current.CancellationToken);Assert.Equal(0,response[0]);Assert.Equal(0,calls);
        }
        for(int i=0;i<30;i++)Assert.True(await InstanceActivation.RequestAsync(name,TestContext.Current.CancellationToken),$"Request {i}: calls={calls}, listener={server.Completion.Status}, error={server.Completion.Exception}");
        Assert.InRange(calls,30,60); // Delivery may repeat after a lost acknowledgement; activation is idempotent.
        server.Dispose();await server.Completion.WaitAsync(TimeSpan.FromSeconds(2),TestContext.Current.CancellationToken);
    }
    [Fact]
    public async Task SilentClientExpiresAndNextRequestWorks()
    {
        string name=Name();int calls=0;using var server=new InstanceActivation(name,()=>{calls++;return Task.CompletedTask;});
        using(var silent=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly))
        {await silent.ConnectAsync(2000,TestContext.Current.CancellationToken);await Task.Delay(1300,TestContext.Current.CancellationToken);}
        Assert.True(await InstanceActivation.RequestAsync(name,TestContext.Current.CancellationToken));Assert.Equal(1,calls);
        server.Dispose();await server.Completion.WaitAsync(TimeSpan.FromSeconds(2),TestContext.Current.CancellationToken);
    }
    [Fact]
    public async Task StalledUiCallbackDoesNotKeepThePipeOccupiedIndefinitely()
    {
        string name=Name();int calls=0;var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server=new InstanceActivation(name,()=>Interlocked.Increment(ref calls)==1?pending.Task:Task.CompletedTask);
        Assert.True(await InstanceActivation.RequestAsync(name,TestContext.Current.CancellationToken));
        Assert.True(calls>=2);
        Assert.True(await InstanceActivation.RequestAsync(name,TestContext.Current.CancellationToken));
        pending.TrySetResult();server.Dispose();await server.Completion.WaitAsync(TimeSpan.FromSeconds(2),TestContext.Current.CancellationToken);
    }
    [Fact]
    public async Task MissingServerAndCancelledCallerFailWithinBoundWithoutCreatingListener()
    {
        Assert.False(await InstanceActivation.RequestAsync(Name(),TestContext.Current.CancellationToken,100));
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();Assert.False(await InstanceActivation.RequestAsync(Name(),cancellation.Token));
    }
    private static string Name()=>"SnapFusion.Activation.Test."+Guid.NewGuid().ToString("N");
}
