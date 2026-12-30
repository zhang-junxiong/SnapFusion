using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace SnapFusion.App.Services;

/// <summary>Bound timing changes to the first interactive frames. Overlapping selection and editor
/// windows share one dispatcher priority. Keep the process priority and other threads untouched.</summary>
internal static class PresentationTiming
{
    [ThreadStatic] private static int presentations;
    [ThreadStatic] private static bool restorePriority;

    private static bool ChangePriority(ThreadPriority from,ThreadPriority to)
    {
        try
        {
            var thread=Thread.CurrentThread;
            if(thread.Priority!=from)return false;
            thread.Priority=to;
            return true;
        }
        catch(Exception e) when (e is ThreadStateException or InvalidOperationException or System.Security.SecurityException)
        { return false; }
    }

    internal static void Begin(Window window)
    {
        window.Dispatcher.VerifyAccess();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10,0,19041) || window.Dispatcher.HasShutdownStarted) return;
        const uint period = 2;
        var timer = new DispatcherTimer(DispatcherPriority.Normal,window.Dispatcher)
            { Interval=TimeSpan.FromMilliseconds(600) };
        bool ended=false;
        void Release(object? sender, EventArgs e)
        {
            if(ended)return;
            ended=true;
            if(--presentations==0 && restorePriority)
            {
                restorePriority=false;
                ChangePriority(ThreadPriority.AboveNormal,ThreadPriority.Normal);
            }
            window.Closed-=Release;
            timer.Tick-=Release;
            timer.Stop();
            _ = timeEndPeriod(period);
        }
        try
        {
            if(timeBeginPeriod(period)!=0)return;
        }
        catch(Exception e) when(e is DllNotFoundException or EntryPointNotFoundException) {return;}
        if(++presentations==1)restorePriority=ChangePriority(ThreadPriority.Normal,ThreadPriority.AboveNormal);
        timer.Tick+=Release;
        window.Closed+=Release;
        timer.Start();
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);
}
