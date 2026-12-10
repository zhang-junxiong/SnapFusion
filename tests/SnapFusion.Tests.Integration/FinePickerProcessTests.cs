using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class FinePickerProcessTests
{
    [Fact]
    public Task BoundedHelperFindsAWindowlessWpfButtonUnderAnOpaqueCover() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            // All windows and contents are owned by this test. Do not activate a
            // window, move the real pointer, read the desktop or inspect user apps.
            var target = new Window
            {
                Width = 240, Height = 160, Left = 80, Top = 80, WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual
            };
            var button = new Button { Width = 92, Height = 34, Content = "Test" };
            target.Content = new Grid { Children = { button } };
            var cover = new Window
            {
                Width = target.Width, Height = target.Height, Left = target.Left, Top = target.Top,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Topmost = true, Content = new Grid()
            };
            try
            {
                target.Show(); target.UpdateLayout();
                var upperLeft = button.PointToScreen(new Point(0, 0));
                var lowerRight = button.PointToScreen(new Point(button.ActualWidth, button.ActualHeight));
                var handle = new WindowInteropHelper(target).Handle;
                cover.Show(); await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var spec = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SnapFusion.exe"))
                    { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
                foreach (string arg in new[] { FineElementPicker.Switch, handle.ToInt64().ToString(CultureInfo.InvariantCulture),
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture),
                    ((int)((upperLeft.X + lowerRight.X) / 2)).ToString(CultureInfo.InvariantCulture),
                    ((int)((upperLeft.Y + lowerRight.Y) / 2)).ToString(CultureInfo.InvariantCulture) })
                    spec.ArgumentList.Add(arg);
                using var helper = Process.Start(spec)!;
                try
                {
                    var output = helper.StandardOutput.ReadToEndAsync(token);
                    await helper.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(4), token);
                    Assert.Equal(0, helper.ExitCode);
                    var lines = (await output).Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    Assert.Contains(lines, row =>
                    {
                        var p = row.Split(',');
                        return p.Length == 4 && Math.Abs(int.Parse(p[0], CultureInfo.InvariantCulture) - upperLeft.X) <= 1 &&
                            Math.Abs(int.Parse(p[1], CultureInfo.InvariantCulture) - upperLeft.Y) <= 1 &&
                            Math.Abs(int.Parse(p[2], CultureInfo.InvariantCulture) - lowerRight.X) <= 1 &&
                            Math.Abs(int.Parse(p[3], CultureInfo.InvariantCulture) - lowerRight.Y) <= 1;
                    });
                }
                finally { if (!helper.HasExited) helper.Kill(); }
            }
            finally { cover.Close(); target.Close(); }
        }, TestContext.Current.CancellationToken, null);
}
