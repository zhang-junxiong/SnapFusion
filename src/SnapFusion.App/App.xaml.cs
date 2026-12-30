using System.IO;
using System.Windows;
using SnapFusion.App.Diagnostics;
using SnapFusion.Infrastructure;
using SnapFusion.App.Services;

namespace SnapFusion.App;

public partial class App : Application
{
    private InstanceMutexLease? instance;
    private InstanceActivation? activation;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        UiTheme.Initialize();
        if ((e.Args.Length == 2 && e.Args[0] == "--manual-pin-recovery") ||
            (e.Args.Length == 4 && e.Args[0] == "--manual-pin-target"))
        {
            int exit;
            try
            {
                exit = e.Args[0] == "--manual-pin-recovery"
                    ? await ManualPinRecoveryProbe.RunAsync(Path.GetFullPath(e.Args[1]))
                    : await ManualPinRecoveryProbe.RunTargetAsync(Path.GetFullPath(e.Args[1]), e.Args[2], int.Parse(e.Args[3]));
            }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--manual-feature-probe")
        {
            int exit;
            try { exit = await ManualFeatureProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--manual-input-probe")
        {
            int exit;
            try { exit = await ManualInputProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--interface-layout")
        {
            int exit;
            try { exit = await InterfaceLayoutProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] is "--navigation-layout" or "--navigation-en" or "--navigation-tw")
        {
            UiText.Initialize(e.Args[0] switch {"--navigation-en"=>"en-US","--navigation-tw"=>"zh-TW",_=>"zh-CN"});
            int exit;
            try { exit = await NavigationProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] is "--inline-ux-probe" or "--inline-ux-latency")
        {
            int exit;
            try { exit = await InlineUxProbe.RunAsync(Path.GetFullPath(e.Args[1]), e.Args[0] == "--inline-ux-latency"); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--workflow-layout")
        {
            int exit;
            try { exit = await WorkflowProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--session-perf")
        {
            int exit;
            try { exit = await SessionPerformanceProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] is "--display-conversion" or "--clipboard-png-compare")
        {
            int exit;
            try { exit = e.Args[0] == "--display-conversion" ? DisplayConversionProbe.Run(Path.GetFullPath(e.Args[1])) : ClipboardPngProbe.Run(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] is "--desktop-timing" or "--desktop-timing-scene" or "--desktop-warm" or "--desktop-warm-scene")
        {
            int exit;
            try
            {
                string directory = Path.GetFullPath(e.Args[1]);
                exit = e.Args[0] switch
                {
                    "--desktop-timing" => await DesktopTimingProbe.RunAsync(directory),
                    "--desktop-warm" => await DesktopTimingProbe.RunAsync(directory, warmSeries: true),
                    _ => await DesktopTimingProbe.SceneAsync(directory, e.Args[0] == "--desktop-warm-scene")
                };
            }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--capture-path")
        {
            int exit;
            try { exit = await CapturePathProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--startup-recovery")
        {
            int exit;
            try { exit = await StartupPinRecoveryProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--tool-layout")
        {
            int exit;
            try { exit = await ToolWindowProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--secondary-layout")
        {
            int exit;
            try { exit = await SecondaryWindowProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--workbench-layout")
        {
            int exit;
            try { exit = await WorkbenchLayoutProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--editable-history")
        {
            int exit;
            try { exit = await EditableHistoryProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--pin-wheel")
        {
            int exit;
            try { exit = await PinWheelProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--pin-capacity")
        {
            int exit;
            try { exit = await PinCapacityProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--import-perf")
        {
            int exit;
            try { exit = await ImportPerformanceProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--output-perf")
        {
            int exit;
            try { exit = await OutputPerformanceProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--preview-perf")
        {
            int exit;
            try { exit = await PreviewPerformanceProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 4 && e.Args[0] == "--privacy-perf")
        {
            int exit;
            try { exit = await PrivacyPerformanceProbe.RunAsync(Path.GetFullPath(e.Args[1]), int.Parse(e.Args[2]), int.Parse(e.Args[3])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--pin-management-poc")
        {
            int exit;
            try { exit = await PinManagementProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception error) when (error is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if(e.Args.Length==2&&e.Args[0]=="--ocr-languages-poc")
        {
            int exit;
            try{exit=await LanguageProbe.RunAsync(Path.GetFullPath(e.Args[1]));}
            catch(Exception ex)when(ex is not OutOfMemoryException){exit=2;}
            Shutdown(exit);return;
        }
        if(e.Args.Length==2&&e.Args[0] is "--pin-interaction-poc" or "--pin-input-fixture")
        {
            int exit;
            try{exit=e.Args[0]=="--pin-input-fixture"?await PinInteractionProbe.RunFixtureAsync(Path.GetFullPath(e.Args[1])):await PinInteractionProbe.RunAsync(Path.GetFullPath(e.Args[1]));}
            catch(Exception ex)when(ex is not OutOfMemoryException){exit=2;}
            Shutdown(exit);return;
        }
        if(e.Args.Length==2&&e.Args[0]=="--activation-poc")
        {
            int exit;
            try{exit=await ActivationProbe.RunAsync(Path.GetFullPath(e.Args[1]));}
            catch(Exception ex)when(ex is not OutOfMemoryException){exit=2;}
            Shutdown(exit);return;
        }
        if(e.Args.Length==2&&e.Args[0]=="--m8-perf")
        {
            int exit;
            try{exit=await M8PerformanceProbe.RunAsync(Path.GetFullPath(e.Args[1]));}
            catch(Exception ex)when(ex is not OutOfMemoryException){exit=2;}
            Shutdown(exit);return;
        }
        if(e.Args.Length is 2 or 3&&e.Args[0]=="--m8-soak")
        {
            int exit;
            try{exit=await M8SoakProbe.RunAsync(Path.GetFullPath(e.Args[1]),e.Args.Length==3?int.Parse(e.Args[2]):28800);}
            catch(Exception ex)when(ex is not OutOfMemoryException){exit=2;}
            Shutdown(exit);return;
        }
        if (e.Args.Length == 2 && e.Args[0] is "--recording-priority-perf" or "--recording-priority-blocked")
        {
            int exit;
            try { exit = await RecordingPriorityProbe.RunAsync(Path.GetFullPath(e.Args[1]), e.Args[0] == "--recording-priority-blocked"); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--remediation-features")
        {
            int exit;
            try { exit = await RemediationFeaturesProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m7-poc")
        {
            int exit;
            try { exit = await M7Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m6-stress")
        {
            int exit;
            try { exit = await M6StressProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m6-poc")
        {
            int exit;
            try { exit = await M6Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m5-poc")
        {
            int exit;
            try { exit = await M5Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m4-poc")
        {
            int exit;
            try { exit = await M4Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit); return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m3-poc")
        {
            int exit;
            try { exit = await M3Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--m2-poc")
        {
            int exit;
            try { exit = await M2Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--selection-poc")
        {
            int exit;
            try { exit = await M1SelectionProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--ui-poc")
        {
            int exit;
            try { exit = await UiProbe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit);
            return;
        }
        if (e.Args.Length == 2 && e.Args[0] == "--poc")
        {
            int exit;
            try { exit = await M0Probe.RunAsync(Path.GetFullPath(e.Args[1])); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { exit = 2; }
            Shutdown(exit);
            return;
        }
        instance = InstanceMutexLease.TryAcquire();
        if (instance is null)
        {
            bool notified=await InstanceActivation.RequestAsync(InstanceActivation.CurrentPipeName);
            if(!notified)MessageBox.Show("SnapFusion 已在运行，但暂时未能唤回窗口。请从通知区域图标打开工作台。","SnapFusion",MessageBoxButton.OK,MessageBoxImage.Information);
            Shutdown();return;
        }
        var log = new SafeDiagnosticsLog(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SnapFusion", "logs"));
        DispatcherUnhandledException += (_, args) => log.Write(DiagnosticEventCode.UnhandledError, args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => log.Write(DiagnosticEventCode.UnhandledError, args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => log.Write(DiagnosticEventCode.UnhandledError, args.Exception);
        var window = WorkbenchWindow.CreatePrimary();
        MainWindow = window;
        window.Show();
        window.StartAutomation();
        try{activation=new InstanceActivation(InstanceActivation.CurrentPipeName,()=>Dispatcher.InvokeAsync(window.ShowWorkbench).Task);}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){log.Write(DiagnosticEventCode.UnhandledError,error);}
    }
    protected override void OnExit(ExitEventArgs e)
    {
        try { activation?.Dispose(); }
        finally { instance?.Dispose(); instance = null; }
        base.OnExit(e);
    }
}
