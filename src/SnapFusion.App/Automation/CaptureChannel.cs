using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using SnapFusion.App.Services;

namespace SnapFusion.App.Automation;

internal sealed record DesktopRequest(string Method,Guid GrantId,bool Mcp,string? Output=null,string? WindowId=null,
    string? Monitor=null,int X=0,int Y=0,int Width=0,int Height=0,int DelayMs=0);
internal sealed record DesktopReply(string? Error,JsonElement? Value);

/// <summary>A separate local, single-request pipe. No application activation, file contents or remote endpoints.</summary>
internal sealed class CaptureChannel : IDisposable
{
    private static string PipeName=>InstanceActivation.CurrentPipeName+".Desktop.1";
    private readonly CancellationTokenSource stop=new();
    private readonly NamedPipeServerStream server=new(PipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance,4096,4096);
    private readonly AutomationPermissions policy;
    private readonly Func<DesktopRequest,AutomationGrant,CancellationToken,Task<object>> respond;
    private readonly Task loop;

    internal CaptureChannel(AutomationPermissions policy,Func<DesktopRequest,AutomationGrant,CancellationToken,Task<object>> respond)
    {
        this.policy=policy;this.respond=respond;
        loop=Task.Run(()=>ServeAsync(stop.Token));
    }

    private async Task ServeAsync(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            bool connected=false;
            try
            {
                await server.WaitForConnectionAsync(token);
                connected=true;
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(4));
                DesktopReply reply;
                Task<int>? disconnected=null;
                try
                {
                    if(!GetNamedPipeClientProcessId(server.SafePipeHandle,out int pid))throw new AutomationFault("ACCESS_DENIED");
                    using var client=Process.GetProcessById(pid);
                    if (!IsSibling(client,"SnapFusion.Cli.exe"))throw new AutomationFault("ACCESS_DENIED");
                    var request=await Receive<DesktopRequest>(server,deadline.Token);
                    var grant=await policy.AuthorizeAsync(AutomationPermissions.CallerOf(client),request.Mcp,deadline.Token);
                    if(!grant.Capture || grant.Id!=request.GrantId)throw new AutomationFault("ACCESS_DENIED");
                    deadline.CancelAfter(TimeSpan.FromSeconds(120));
                    using var cancel=CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
                    // EOF or extra data revokes a pending prompt, including on client timeout.
                    disconnected=server.ReadAsync(new byte[1].AsMemory(),deadline.Token).AsTask();
                    var pending=respond(request,grant,cancel.Token);
                    if(await Task.WhenAny(pending,disconnected)!=pending)cancel.Cancel();
                    var value=await pending;
                    reply=new(null,JsonSerializer.SerializeToElement(value,EvidenceBundle.Json));
                }
                catch(AutomationFault e){reply=new(e.Code,null);}
                catch(OperationCanceledException){reply=new("CANCELLED",null);}
                catch(Exception e) when(e is not OutOfMemoryException){reply=new("DESKTOP_REQUEST_FAILED",null);}
                deadline.CancelAfter(TimeSpan.FromSeconds(3));
                await Send(server,reply,deadline.Token);
                // Give the peer time to consume the response before Disconnect discards unread bytes.
                disconnected??=server.ReadAsync(new byte[1].AsMemory(),deadline.Token).AsTask();
                await disconnected;
            }
            catch(Exception e) when(e is not OutOfMemoryException)
            {
                if(!connected && !token.IsCancellationRequested)await Task.Delay(100);
            }
            finally
            {
                if(connected && !token.IsCancellationRequested)
                {
                    try{server.Disconnect();}catch(Exception e)when(e is IOException or InvalidOperationException){ }
                }
            }
        }
    }

    internal static async Task<JsonElement> RequestAsync(DesktopRequest request,CancellationToken token)
    {
        try
        {
            using var pipe=new NamedPipeClientStream(".",PipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(1800,token);
            if(!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out int pid))throw new AutomationFault("DESKTOP_UNAVAILABLE");
            using var host=Process.GetProcessById(pid);
            if(!IsSibling(host,"SnapFusion.exe"))throw new AutomationFault("DESKTOP_UNAVAILABLE");
            await Send(pipe,request,token);
            var response=await Receive<DesktopReply>(pipe,token);
            return response.Value??throw new AutomationFault(response.Error??"DESKTOP_UNAVAILABLE");
        }
        catch(Exception e) when(e is TimeoutException or IOException or InvalidOperationException or UnauthorizedAccessException)
        { throw new AutomationFault("DESKTOP_UNAVAILABLE"); }
    }

    private static bool IsSibling(Process p,string name) => !p.HasExited &&
        string.Equals(p.MainModule?.FileName,Path.Combine(AppContext.BaseDirectory,name),StringComparison.OrdinalIgnoreCase);

    private static async Task Send<T>(Stream pipe,T value,CancellationToken token)
    {
        var data=JsonSerializer.SerializeToUtf8Bytes(value);
        if(data.Length>16384)throw new AutomationFault("INVALID_REQUEST");
        byte[] header=new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header,data.Length);
        await pipe.WriteAsync(header,token);await pipe.WriteAsync(data,token);await pipe.FlushAsync(token);
    }

    private static async Task<T> Receive<T>(Stream pipe,CancellationToken token)
    {
        var header=new byte[4];
        await pipe.ReadExactlyAsync(header.AsMemory(),token);
        var n=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(n is <2 or >16384)throw new AutomationFault("INVALID_REQUEST");
        byte[] bytes=new byte[n];
        await pipe.ReadExactlyAsync(bytes.AsMemory(),token);
        return JsonSerializer.Deserialize<T>(bytes)??throw new AutomationFault("INVALID_REQUEST");
    }

    public void Dispose()
    {
        stop.Cancel();
        server.Dispose();
        _=loop.ContinueWith(_=>stop.Dispose(),TaskScheduler.Default);
    }

    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int pid);
    [DllImport("kernel32.dll")] private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int pid);
}
