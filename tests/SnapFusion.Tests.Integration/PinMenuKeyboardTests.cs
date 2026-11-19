using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Capture.Windows;
using SnapFusion.Core.Geometry;
using SnapFusion.Pin.Windows;

namespace SnapFusion.Tests.Integration;

/// <summary>G04: the real pin context menu must take effective keyboard focus, navigate and close with Esc.</summary>
public sealed class PinMenuKeyboardTests
{
    [Fact]
    public Task RealContextMenuTakesForegroundFocusNavigatesAndEscCloses() => OnSta(() =>
    {
        int copyCount = 0;
        using var manager = new PinManager(copy: _ => copyCount++);
        var geometry = new DisplayGeometryService();
        var cursor = geometry.GetCursorPosition();
        Assert.Contains(geometry.GetDisplays(), display => display.WorkingArea.Contains(cursor));
        var pin = manager.Create(Fixture(160, 100), new PixelPoint(cursor.X - 80, cursor.Y - 50));
        var fixture = new Window { Width = 200, Height = 120, Left = 300, Top = 300, ShowActivated = true };
        try
        {
            fixture.Show(); fixture.Activate(); Pump();
            OpenMenu(pin);
            var menu = pin.ContextMenu ?? throw new InvalidOperationException("Pin context menu was not created.");
            var diagnosticPopup = PresentationSource.FromVisual(menu) as HwndSource;
            Assert.True(menu.IsOpen,
                $"isOpen={menu.IsOpen} foreground={GetForegroundWindow()} popup={diagnosticPopup?.Handle} " +
                $"focus={Keyboard.FocusedElement?.GetType().Name ?? "null"} focusWithin={menu.IsKeyboardFocusWithin}");
            var popup = (HwndSource?)PresentationSource.FromVisual(menu);
            Assert.NotNull(popup);
            var host = pin.MenuHost ?? throw new InvalidOperationException("The keyboard menu host was not created.");
            nint hostHandle = new WindowInteropHelper(host).Handle;
            Assert.Equal(hostHandle, GetForegroundWindow());
            SendKey(popup.Handle, 0x28); // Down: highlight the first enabled item.
            Assert.True(menu.IsOpen, "Arrow navigation must not close the menu.");
            Assert.Contains(menu.Items.OfType<MenuItem>(), item => ReferenceEquals(item.Background, SystemColors.HighlightBrush));
            SendKey(popup.Handle, 0x0D); // Enter: invoke the highlighted item.
            Pump();
            Assert.True(copyCount == 1,
                $"copyCount={copyCount} open={menu.IsOpen} focus={Keyboard.FocusedElement?.GetType().Name ?? "null"}");
            Assert.False(menu.IsOpen, "Enter must close the menu after invoking the item.");
            Assert.True(IsWindow(pin.WindowHandle), "Menu invocation must not close the pin.");

            OpenMenu(pin);
            menu = pin.ContextMenu!;
            host = pin.MenuHost ?? throw new InvalidOperationException("The keyboard menu host was not recreated.");
            hostHandle = new WindowInteropHelper(host).Handle;
            var reopenedPopup = (HwndSource?)PresentationSource.FromVisual(menu);
            Assert.NotNull(reopenedPopup);
            SendKey(reopenedPopup.Handle, 0x1B); // Esc.
            Pump();
            Assert.False(menu.IsOpen, "Esc must close the pin menu.");
            Assert.True(IsWindow(pin.WindowHandle));
        }
        finally
        {
            manager.CloseAll(); fixture.Close();
        }
    });

    private static void OpenMenu(PinWindow pin)
    {
        nint handle = pin.WindowHandle;
        int client = (10 & 0xffff) | (10 << 16);
        SendMessage(handle, 0x0200, 0, client);
        SendMessage(handle, 0x0204, 2, client);
        SendMessage(handle, 0x0205, 0, client);
        Pump();
    }

    private static void SendKey(nint target, int key)
    {
        SendMessage(target, 0x0100, key, 1);
        SendMessage(target, 0x0101, key, unchecked((int)0xC0000001));
        Pump();
    }

    private static BitmapSource Fixture(int width, int height)
    {
        var pixels = new byte[width * height * 4];
        for (int index = 0; index < pixels.Length; index += 4)
        {
            pixels[index] = (byte)(index % 251); pixels[index + 1] = 127; pixels[index + 2] = 31; pixels[index + 3] = 255;
        }
        var image = BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, width * 4);
        image.Freeze(); return image;
    }

    private static void Pump() => Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));

    private static async Task OnSta(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            SetThreadDpiAwarenessContext(new nint(-4));
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.BeginInvoke(() =>
            {
                try { action(); done.TrySetResult(); }
                catch (Exception error) { done.TrySetException(error); }
                finally { dispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern nint SetThreadDpiAwarenessContext(nint context);
}
