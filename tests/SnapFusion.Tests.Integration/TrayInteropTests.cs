using System.Runtime.InteropServices;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class TrayInteropTests
{
    [Fact]
    public async Task HiddenTopLevelTrayWindowIsRegisteredAndDestroyedOnDispose()
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                int callbackCount = 0;
                for (int cycle = 0; cycle < 3; cycle++)
                {
                    using var tray = new TrayService(() => callbackCount++, () => callbackCount++, () => callbackCount++);
                    tray.AddMenuAction("测试附加菜单", () => callbackCount++);
                    nint handle = tray.WindowHandle;
                    Assert.NotEqual(0, handle);
                    Assert.True(IsWindow(handle));
                    Assert.False(IsWindowVisible(handle));
                    Assert.Equal(0, GetParent(handle));
                    Assert.Equal(handle, GetAncestor(handle, 2)); // GA_ROOT, not HWND_MESSAGE
                    Assert.True(tray.IsRegistered, "Shell_NotifyIcon rejected this test's tray icon.");
                    tray.Dispose();
                    tray.Dispose();
                    Assert.False(tray.IsRegistered);
                    Assert.Equal(0, tray.WindowHandle);
                    Assert.False(IsWindow(handle));
                }
                Assert.Equal(0, callbackCount); // No user input or synthetic click injection.
                completed.SetResult();
            }
            catch (Exception error) { completed.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "SnapFusion tray lifecycle test" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await completed.Task.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    private static extern nint GetParent(nint window);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);
}
