using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SnapFusion.Worker.Protocol;

namespace SnapFusion.App.Services;

/// <summary>One bounded child per request; no content is written to disk, arguments or logs.</summary>
internal sealed partial class WorkerClient : IDisposable
{
    private readonly string executable;
    private readonly TimeSpan timeout;
    internal static readonly SemaphoreSlim Gate = new(1, 1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly CancellationToken lifetimeToken;
    private readonly object sync = new();
    private Process? active;
    private int disposed;
    internal int? ActiveProcessId { get { lock (sync) return active?.Id; } }

    public WorkerClient(string? executable = null, TimeSpan? timeout = null)
    {
        this.executable = Path.GetFullPath(executable ?? Path.Combine(AppContext.BaseDirectory, "worker", "SnapFusion.Worker.exe"));
        this.timeout = timeout ?? TimeSpan.FromSeconds(30);
        if (this.timeout <= TimeSpan.Zero || this.timeout > TimeSpan.FromMinutes(2)) throw new ArgumentOutOfRangeException(nameof(timeout));
        lifetimeToken = lifetime.Token;
    }

    public async Task<WorkerPacket<WorkerResponse>> RunAsync(WorkerRequest request, ReadOnlyMemory<byte> pixels, CancellationToken token = default, bool background = false)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
        if(request.Operation==WorkerOperation.Compare)WorkerWire.ValidateComparison(request,pixels.Length);
        else if (request.Operation is WorkerOperation.Ocr or WorkerOperation.DecodeQr)
            WorkerWire.ValidateImage(request.Width, request.Height, pixels.Length);
        else if (request.Operation != WorkerOperation.GenerateQr || pixels.Length != 0) throw new InvalidDataException("INVALID_OPERATION");
        using var yield = background ? new CancellationTokenSource() : null;
        using var waiting = yield is null ? CancellationTokenSource.CreateLinkedTokenSource(token, lifetimeToken)
            : CancellationTokenSource.CreateLinkedTokenSource(token, lifetimeToken, yield.Token);
        if (yield is not null)
        {
            waiting.Token.ThrowIfCancellationRequested();
            if (!TryEnterBackground(yield)) throw new WorkerYieldException();
        }
        else if (!await TryEnterForegroundAsync(waiting.Token).ConfigureAwait(false))
            throw new InvalidOperationException("另一项离线任务正在进行，请完成或取消后重试。");
        try
        {
            waiting.Token.ThrowIfCancellationRequested();
            if (!File.Exists(executable)) throw new FileNotFoundException("离线处理组件缺失，请重新解压完整便携包。");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(waiting.Token);
            deadline.CancelAfter(timeout);
            using var job = WorkerJob.Create();
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executable)
                {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    WorkingDirectory = Path.GetDirectoryName(executable)!
                }
            };
            Task? drain = null;
            try
            {
                process.Start();
                lock (sync) active = process;
                job.Attach(process);
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
                using var cancel = deadline.Token.Register(() => Kill(process));
                drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
                await WorkerWire.WriteAsync(process.StandardInput.BaseStream, request, pixels, deadline.Token).ConfigureAwait(false);
                process.StandardInput.Close();
                var result = await WorkerWire.ReadAsync<WorkerResponse>(process.StandardOutput.BaseStream, deadline.Token).ConfigureAwait(false);
                await process.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                if (result.Message.Success && process.ExitCode != 0) throw new IOException("离线处理进程提前退出。");
                return result;
            }
            catch (Exception) when (deadline.IsCancellationRequested)
            {
                waiting.Token.ThrowIfCancellationRequested();
                throw new TimeoutException("离线处理超时，已终止该任务。截图和贴图仍可使用。");
            }
            finally
            {
                Kill(process);
                job.Dispose();
                lock (sync) active = null;
                if (drain is not null) { try { await drain.ConfigureAwait(false); } catch (Exception) { } }
            }
        }
        catch (OperationCanceledException) when (yield?.IsCancellationRequested == true &&
            !token.IsCancellationRequested && !lifetimeToken.IsCancellationRequested) { throw new WorkerYieldException(); }
        finally
        {
            if (yield is null) Gate.Release();
            else ReleaseBackground();
        }
    }

    private static void Kill(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        lifetime.Cancel();
        lock (sync) { if (active is not null) Kill(active); }
        lifetime.Dispose();
    }

    internal sealed class WorkerJob : SafeHandleZeroOrMinusOneIsInvalid
    {
        private WorkerJob() : base(true) { }
        internal static WorkerJob Create()
        {
            WorkerJob job = CreateJobObjectW(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            var info = new ExtendedLimits
            {
                Basic = new BasicLimits { LimitFlags = 0x2000 | 0x100 | 0x8, ActiveProcessLimit = 1 },
                ProcessMemoryLimit = 768u * 1024u * 1024u
            };
            if (!SetInformationJobObject(job, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimits>()))
            { int error = Marshal.GetLastWin32Error(); job.Dispose(); throw new Win32Exception(error); }
            return job;
        }
        internal void Attach(Process process)
        { if (!AssignProcessToJobObject(this, process.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error()); }
        internal bool TryTerminate()
        {
            // The kernel already owns the membership list, including any nested child jobs.
            // Avoid enumerating unrelated desktop processes during a capture deadline.
            if (IsInvalid || IsClosed) return false;
            try { return TerminateJobObject(this, uint.MaxValue); }
            catch (ObjectDisposedException) { return false; }
        }
        protected override bool ReleaseHandle() => CloseHandle(handle);

        [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
        {
            public long PerProcessUserTime, PerJobUserTime;
            public uint LimitFlags;
            public nuint MinimumWorkingSet, MaximumWorkingSet;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)] private struct IoCounters
        { public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes; }
        [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
        {
            public BasicLimits Basic;
            public IoCounters Io;
            public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemory, PeakJobMemory;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern WorkerJob CreateJobObjectW(IntPtr attributes, string? name);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetInformationJobObject(WorkerJob job, int informationClass, ref ExtendedLimits information, uint length);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AssignProcessToJobObject(WorkerJob job, IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TerminateJobObject(WorkerJob job, uint exitCode);
        [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
    }
}
