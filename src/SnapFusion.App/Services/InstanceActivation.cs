using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace SnapFusion.App.Services;

/// <summary>Same-user/elevation local one-byte activation only; carries no paths, text or image data.</summary>
internal sealed class InstanceActivation : IDisposable
{
    private readonly CancellationTokenSource lifetime=new();
    private readonly NamedPipeServerStream server;
    private readonly Func<Task> activate;
    private int disposed;
    public Task Completion{get;}
    public static string CurrentPipeName
    {
        get
        {
            using var identity=WindowsIdentity.GetCurrent();
            using var process=Process.GetCurrentProcess();
            string user=identity.User?.Value??throw new InvalidOperationException("ACTIVATION_USER");
            return $"SnapFusion.Activation.{process.SessionId}.{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(user)))[..24]}";
        }
    }
    public InstanceActivation(string pipeName,Func<Task> activate)
    {
        ArgumentNullException.ThrowIfNull(activate);this.activate=activate;
        server=new NamedPipeServerStream(pipeName,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance,1,1);
        Completion=ListenAsync(lifetime.Token);
    }
    private async Task ListenAsync(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            bool connected=false;
            try
            {
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                connected=true;
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(TimeSpan.FromSeconds(1));
                byte[] command=new byte[1];await server.ReadExactlyAsync(command,deadline.Token).ConfigureAwait(false);
                if(command[0]==1&&!token.IsCancellationRequested)await activate().WaitAsync(deadline.Token).ConfigureAwait(false);
                command[0]=command[0]==1?(byte)1:(byte)0;
                await server.WriteAsync(command,deadline.Token).ConfigureAwait(false);await server.FlushAsync(deadline.Token).ConfigureAwait(false);
                // DisconnectNamedPipe discards unread outbound bytes. Let the client read the
                // acknowledgement and close its end, with the same bounded deadline.
                await server.ReadAsync(command,deadline.Token).ConfigureAwait(false);
            }
            catch(Exception error)when(error is IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException){ }
            // EOF changes IsConnected to false, but the native server still needs Disconnect
            // before reuse. Do not leave that broken pipe spinning in WaitForConnection.
            finally{if(connected&&!token.IsCancellationRequested){try{server.Disconnect();}catch(IOException){ }catch(ObjectDisposedException){ }}}
        }
    }
    public static async Task<bool> RequestAsync(string pipeName,CancellationToken token=default,int timeoutMilliseconds=3000)
    {
        if(timeoutMilliseconds is <1 or >10000)throw new ArgumentOutOfRangeException(nameof(timeoutMilliseconds));
        using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);deadline.CancelAfter(timeoutMilliseconds);
        try
        {
            while(true)
            {
                deadline.Token.ThrowIfCancellationRequested();
                try
                {
                    using var client=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                    await client.ConnectAsync(deadline.Token).ConfigureAwait(false);
                    // Windows may refuse foreground permission; showing the existing window still works.
                    if(GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(),out uint processId))AllowSetForegroundWindow(processId);
                    await client.WriteAsync(new byte[]{1},deadline.Token).ConfigureAwait(false);await client.FlushAsync(deadline.Token).ConfigureAwait(false);
                    byte[] acknowledged=new byte[1];await client.ReadExactlyAsync(acknowledged,deadline.Token).ConfigureAwait(false);
                    return acknowledged[0]==1;
                }
                // A rapid second launch can race the previous connection's disconnect.
                // Showing the window is idempotent; retry only within the original deadline.
                catch(IOException){await Task.Delay(25,deadline.Token).ConfigureAwait(false);}
            }
        }
        catch(Exception error)when(error is IOException or OperationCanceledException or UnauthorizedAccessException){return false;}
    }
    public void Dispose()
    {if(Interlocked.Exchange(ref disposed,1)!=0)return;lifetime.Cancel();server.Dispose();lifetime.Dispose();}
    [DllImport("kernel32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetNamedPipeServerProcessId(nint pipe,out uint processId);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool AllowSetForegroundWindow(uint processId);
}
