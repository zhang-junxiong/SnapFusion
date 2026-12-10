using System.IO;
using SnapFusion.App.Diagnostics;

namespace SnapFusion.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == Services.FineElementPicker.Switch)
            return Services.FineElementPicker.Run(args);
        if(args.Length==2&&args[0]=="--activation-send"&&args[1].StartsWith("SnapFusion.Activation.Test.",StringComparison.Ordinal))
            return Services.InstanceActivation.RequestAsync(args[1]).GetAwaiter().GetResult()?0:1;
        // Clipboard isolation must happen before WPF/OLE creates any windows or hooks.
        if (args.Length == 3 && args[0] == "--clipboard-timing-reader")
            return ClipboardProbe.RunReader(args[1], args[2]);
        if (args.Length == 2 && args[0] == "--clipboard-warm")
            return ClipboardProbe.Run(Path.GetFullPath(args[1]), series: true);
        if (args.Length == 2 && args[0] == "--clipboard-poc")
            return ClipboardProbe.Run(Path.GetFullPath(args[1]));
        // Owned WPF UI must remain visible when the desktop's hardware composition path fails.
        // This is process-local; the isolated WGC/D3D capture worker still uses its native device.
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        // Must run before any window or worker exists so the idle host is never throttled.
        Services.ProcessTuning.Apply();
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
