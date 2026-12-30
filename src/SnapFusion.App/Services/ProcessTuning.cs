using System.Runtime.InteropServices;

namespace SnapFusion.App.Services;

/// <summary>
/// Keeps the idle host responsive for the first capture after a pause.
/// Windows applies power throttling (EcoQoS) to a process that has been sitting in
/// the background, and a throttled process runs the whole capture path at reduced
/// speed. Measured on the packaged build with the same button path: 165 ms warm
/// versus 480-520 ms while throttled, which the user sees as a stuttering first
/// capture that recovers on the next attempt.
/// </summary>
internal static class ProcessTuning
{
    private const int ProcessPowerThrottling = 4;
    // PROCESS_INFORMATION_CLASS.ProcessMemoryPriority is 0. The value 5 is
    // MEMORY_PRIORITY_NORMAL, not the information class (5 is reserved).
    private const int ProcessMemoryPriority = 0;
    private const uint ExecutionSpeed = 1;
    private const uint MemoryPriorityNormal = 5;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    /// <summary>Best effort: an unsupported or denied call leaves the host working untuned.</summary>
    internal static void Apply()
    {
        nint process = GetCurrentProcess();
        try
        {
            // Declaring EXECUTION_SPEED in ControlMask with StateMask 0 opts out of the
            // default background throttling instead of asking for it.
            var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = 0 };
            _ = SetProcessInformation(process, ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf<PowerThrottlingState>());
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
        try
        {
            // Keep the capture buffers out of the low-priority trim set while hidden.
            uint priority = MemoryPriorityNormal;
            _ = SetProcessInformation(process, ProcessMemoryPriority, ref priority, sizeof(uint));
        }
        catch (Exception error) when (error is not OutOfMemoryException) { }
    }

    internal static uint? ReadMemoryPriority()
    {
        try
        {
            return GetProcessInformation(GetCurrentProcess(),ProcessMemoryPriority,out uint priority,sizeof(uint))?priority:null;
        }
        catch(EntryPointNotFoundException) { return null; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessInformation(nint process, int informationClass, out uint information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(nint process, int informationClass, ref PowerThrottlingState information, uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetProcessInformation(nint process, int informationClass, ref uint information, uint size);

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentProcess();
}
