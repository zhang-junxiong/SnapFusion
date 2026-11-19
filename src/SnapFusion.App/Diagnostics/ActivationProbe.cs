using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using SnapFusion.App.Services;
using SnapFusion.Infrastructure;

namespace SnapFusion.App.Diagnostics;

public static class ActivationProbe
{
    public static async Task<int> RunAsync(string directory)
    {
        if(Directory.Exists(directory)&&Directory.EnumerateFileSystemEntries(directory).Any())throw new IOException("ACTIVATION_DIRECTORY_NOT_EMPTY");
        Directory.CreateDirectory(directory);string data=Path.Combine(directory,"isolated-app");
        new AppSettingsStore(Path.Combine(data,"config.json")).Save(new AppSettings{HistoryEnabled=false,SensitiveMode=true,
            CaptureHotkeyEnabled=false,PinVisibilityHotkeyEnabled=false,PinTopmostHotkeyEnabled=false,PinRecoverHotkeyEnabled=false});
        var window=new WorkbenchWindow(false,data);var checks=new Dictionary<string,bool>();string? failure=null;
        string pipe="SnapFusion.Activation.Test."+Guid.NewGuid().ToString("N");
        using var server=new InstanceActivation(pipe,()=>window.Dispatcher.InvokeAsync(window.ShowWorkbench).Task);
        try
        {
            window.Show();await window.PersistenceReady;window.Hide();Check("initial-workbench-hidden",!window.IsVisible);
            await Child();Check("child-restores-hidden-workbench",window.IsVisible);
            window.WindowState=WindowState.Minimized;await Child();Check("child-restores-minimized-workbench",window.IsVisible&&window.WindowState==WindowState.Normal);
            server.Dispose();await server.Completion.WaitAsync(TimeSpan.FromSeconds(2));
            Check("listener-exits",server.Completion.IsCompletedSuccessfully);
            Check("closed-listener-is-not-acknowledged",!await InstanceActivation.RequestAsync(pipe,timeoutMilliseconds:150));
        }
        catch(Exception error)when(error is not OutOfMemoryException){failure=error.GetType().Name+":"+error.HResult.ToString("X8");}
        finally{server.Dispose();await window.CloseSessionAsync();}
        File.WriteAllText(Path.Combine(directory,"report.json"),JsonSerializer.Serialize(new{checks,failure},new JsonSerializerOptions{WriteIndented=true}));
        return failure is null?0:1;
        void Check(string name,bool passed){checks[name]=passed;if(!passed)throw new InvalidOperationException(name);}
        async Task Child()
        {
            var start=new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory,"SnapFusion.exe")){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            start.ArgumentList.Add("--activation-send");start.ArgumentList.Add(pipe);
            using var process=Process.Start(start)??throw new InvalidOperationException("ACTIVATION_CHILD");
            try{await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(6));}
            catch(TimeoutException){process.Kill(true);throw;}
            if(process.ExitCode!=0)throw new InvalidOperationException("ACTIVATION_CHILD_EXIT");
        }
    }
}
