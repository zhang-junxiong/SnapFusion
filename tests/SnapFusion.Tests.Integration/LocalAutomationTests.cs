using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App.Automation;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Capture.Windows;
using SnapFusion.Cli;
using SnapFusion.Core.Geometry;
using SnapFusion.Infrastructure;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class LocalAutomationTests
{
    private sealed class Profile : IDisposable
    {
        internal readonly string Folder=Directory.CreateTempSubdirectory("SnapFusion-tools-").FullName;
        internal readonly AutomationPermissions Policy;
        internal readonly AppSettingsStore Settings;
        internal readonly string Caller=Environment.ProcessPath!;
        internal readonly LocalTools Host;
        internal Profile()
        {
            Policy=new(Folder);
            Settings=new(Path.Combine(Folder,"config.json"));
            Settings.Save(new());
            Host=new(Policy,()=>Caller);
        }
        internal async Task<AutomationGrant> Grant(CancellationToken token,bool mcp=true,bool capture=false)
        {
            var app=new AutomationGrant(Guid.NewGuid(),Caller,await AutomationPermissions.DigestAsync(Caller,token),Folder,mcp,capture);
            Policy.Store([app]);
            return app;
        }
        internal void Seed()
        {
            byte[] data=Enumerable.Repeat((byte)255,320*160*4).ToArray();
            void Save(string name)
            {
                var image=BitmapSource.Create(320,160,96,96,PixelFormats.Bgra32,null,data,320*4);
                image.Freeze();
                File.WriteAllBytes(Path.Combine(Folder,name),ImageTransfer.EncodePng(image));
            }
            Save("before.png");
            for(int i=0;i<10;i++)Array.Fill(data,(byte)22,i*4,3);
            Save("after.png");
        }
        public void Dispose()=>Directory.Delete(Folder,true);
    }
    private static JsonElement Value(object? o)=>JsonSerializer.SerializeToElement(o,LocalTools.Json);
    private static JsonElement Request(string json)=>JsonSerializer.Deserialize<JsonElement>(json);

    [Fact]
    public async Task GrantBindsToLauncherBytesScopeAndSensitiveModeAndCanBeRevoked()
    {
        using var p=new Profile();
        var token=TestContext.Current.CancellationToken;
        Task<ToolResult> Call(bool mcp=false)=>p.Host.InvokeAsync("ocr_image",Value(new{image="missing.png"}),mcp,token);
        Assert.Equal("ACCESS_DENIED",(await Call()).Error);
        var app=await p.Grant(token,mcp:false);
        Assert.Equal("NOT_FOUND",(await Call()).Error);
        Assert.Equal("ACCESS_DENIED",(await Call(true)).Error);
        Assert.Equal("ACCESS_DENIED",(await p.Host.InvokeAsync("list_monitors",Value(new{}),false,token)).Error);
        p.Settings.Save(new(){SensitiveMode=true});
        Assert.Equal("PRIVACY_BLOCKED",(await Call()).Error);
        p.Settings.Save(new());
        p.Policy.Store([app with{Sha256=new string('A',64)}]);
        Assert.Equal("APPLICATION_CHANGED",(await Call()).Error);
        p.Policy.Store([]);
        Assert.Equal("REVOKED",Assert.Throws<AutomationFault>(()=>p.Policy.EnsureActive(app)).Code);
        Assert.Equal("ACCESS_DENIED",(await Call()).Error);
        Assert.False(File.Exists(Path.Combine(p.Folder,"missing.png")));
    }

    [Fact]
    public async Task CommandAndMcpRunTheLocalWorkerAndCreateVerifiableFilesWithoutTouchingInputs()
    {
        using var p=new Profile();
        var token=TestContext.Current.CancellationToken;
        await p.Grant(token);p.Seed();
        string[] args=["compare_images","--before","before.png","--after","after.png","--output","delta.png","--ignore","0,0,3,1"];
        var r=await p.Host.InvokeAsync(args[0],SnapFusion.Cli.Program.Arguments(args),false,token);
        Assert.True(r.Ok,r.Error);
        var report=Value(r.Result);
        Assert.Equal(7,report.GetProperty("comparison").GetProperty("metrics").GetProperty("changedPixels").GetInt64());
        Assert.Equal("FILE_EXISTS",(await p.Host.InvokeAsync(args[0],SnapFusion.Cli.Program.Arguments(args),true,token)).Error);
        var bundle=await p.Host.InvokeAsync("export_evidence",Value(new {image="after.png",before="before.png",
            caseId="C0005",output="C0005.zip",ignore=new[]{new{x=0,y=0,width=320,height=160}}}),true,token);
        Assert.True(bundle.Ok,bundle.Error);
        var output=Value(bundle.Result);
        Assert.Equal("REVIEW",output.GetProperty("disposition").GetString());
        Assert.Equal("NO_COMPARABLE_PIXELS",output.GetProperty("comparison").GetProperty("status").GetString());
        using var zip=ZipFile.OpenRead(Path.Combine(p.Folder,"C0005.zip"));
        Assert.Equal(7,zip.Entries.Count);
        var manifest=await new StreamReader(await zip.GetEntry("manifest.json")!.OpenAsync(token)).ReadToEndAsync(token);
        Assert.DoesNotContain(p.Folder,manifest);
        Assert.Equal(await AutomationPermissions.DigestAsync(Path.Combine(p.Folder,"after.png"),token),
            Request(manifest).GetProperty("sourceSha256").GetString());
        Assert.Empty(Directory.EnumerateFiles(p.Folder,".sf-*"));
    }

    [Fact]
    public Task GeneratedCasePreservesRealWorkerResultsAndOnlyIgnoresTheClock()=>
        G02TestSupport.RunOnStaDispatcherAsync(async(token,_)=>
        {
            using var profile=new Profile();
            await profile.Grant(token);
            void Render(string file,bool changed)
            {
                var visual=new DrawingVisual();
                using(var d=visual.RenderOpen())
                {
                    var ink=new SolidColorBrush(Color.FromRgb(23,43,65));
                    var blue=new SolidColorBrush(Color.FromRgb(25,87,170));
                    var state=new SolidColorBrush(changed?Color.FromRgb(174,44,37):Color.FromRgb(10,117,77));
                    void Label(string text,int x,int y,int size,Brush color) => d.DrawText(new FormattedText(text,
                        System.Globalization.CultureInfo.InvariantCulture,System.Windows.FlowDirection.LeftToRight,
                        new Typeface("Segoe UI"),size,color,1),new System.Windows.Point(x,y));
                    d.DrawRectangle(Brushes.White,null,new System.Windows.Rect(0,0,960,424));
                    d.DrawRectangle(blue,null,new System.Windows.Rect(0,0,960,8));
                    Label("SNAPFUSION    /    TEST FIXTURE",44,30,21,blue);
                    Label(changed?"09:32:14":"09:31:42",774,28,25,ink);
                    Label("Device connection",44,85,44,ink);
                    Label("Case   DEMO-001",46,161,27,ink);
                    d.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(242,246,251)),null,
                        new System.Windows.Rect(42,226,876,117),12,12);
                    d.DrawEllipse(state,null,new System.Windows.Point(82,283),9,9);
                    Label(changed?"Access denied":"Connected",111,259,32,state);
                    Label(changed?"0x80070005":"0x00000000",610,258,34,state);
                    Label("Simulated data only",44,366,19,ink);
                }
                var bitmap=new RenderTargetBitmap(960,424,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);bitmap.Freeze();
                File.WriteAllBytes(Path.Combine(profile.Folder,file),ImageTransfer.EncodePng(bitmap));
            }
            Render("before.png",false);Render("after.png",true);
            const string name="Case-DEMO-001.zip";
            var request=SnapFusion.Cli.Program.Arguments(["export_evidence","--image","after.png","--before","before.png",
                "--ignore","750,16,204,62","--case-id","DEMO-001","--output",name]);
            var result=await profile.Host.InvokeAsync("export_evidence",request,false,token);
            Assert.True(result.Ok,result.Error);
            var path=Path.Combine(profile.Folder,name);
            using var archive=ZipFile.OpenRead(path);
            async Task<JsonElement> JsonEntry(string entry)
            {
                using var stream=await archive.GetEntry(entry)!.OpenAsync(token);
                return await JsonSerializer.DeserializeAsync<JsonElement>(stream,cancellationToken:token);
            }
            var ocr=await JsonEntry("ocr.json");
            Assert.True(ocr.GetProperty("lines").GetArrayLength()>0);
            var metrics=(await JsonEntry("comparison.json")).GetProperty("metrics");
            Assert.Equal(960*424-204*62,metrics.GetProperty("comparedPixels").GetInt64());
            Assert.True(metrics.GetProperty("changedPixels").GetInt64()>0);
            Assert.Equal("REVIEW",(await JsonEntry("manifest.json")).GetProperty("disposition").GetString());
            if(Environment.GetEnvironmentVariable("SNAPFUSION_CASE_EVIDENCE") is {Length:>0} output)
            {
                Directory.CreateDirectory(output);
                File.Copy(path,Path.Combine(output,name),false);
            }
        },TestContext.Current.CancellationToken,null);

    [Fact]
    public Task OcrCliKeepsSourceAndLocations() => G02TestSupport.RunOnStaDispatcherAsync(async(token,_)=>
    {
        using var p=new Profile();
        await p.Grant(token);
        var fixture=M4Probe.Fixture();
        await ImageTransfer.SaveAsync(fixture,Path.Combine(p.Folder,"中文.png"),token);
        var result=await p.Host.InvokeAsync("ocr_image",Value(new{image="中文.png"}),false,token);
        Assert.True(result.Ok,result.Error);
        Assert.Contains(Value(result.Result).GetProperty("ocr").GetProperty("lines").EnumerateArray(),
            line=>line.GetProperty("text").GetString()!.Contains("2026") && line.GetProperty("bounds").GetProperty("width").GetInt32()>0);
    },TestContext.Current.CancellationToken,null);

    [Theory]
    [InlineData("../test.png")]
    [InlineData(@"c:\test.png")]
    [InlineData(@"subfolder\file.png")]
    [InlineData("file.png:something.png")]
    [InlineData("COM1.png")]
    [InlineData("a.gif")]
    [InlineData("test.png ")]
    [InlineData("a.txt")]
    public void FileNamesNeverProvidePathsOrDeviceAccess(string name)=>
        Assert.Throws<AutomationFault>(()=>AutomationFiles.FileName(name,".png"));

    [Fact]
    public async Task HardlinksAndMalformedPoliciesCannotBroadenFileAccess()
    {
        var token=TestContext.Current.CancellationToken;
        using var p=new Profile();
        var grant=await p.Grant(token);p.Seed();
        Assert.True(CreateHardLink(Path.Combine(p.Folder,"linked.png"),Path.Combine(p.Folder,"before.png"),0));
        var file=new AutomationFiles(p.Policy,grant);
        var e=await Assert.ThrowsAsync<AutomationFault>(()=>file.ReadAsync("linked.png",token));
        Assert.Equal("LINK_NOT_ALLOWED",e.Code);
        await File.WriteAllTextAsync(Path.Combine(p.Folder,"config.json"),"""{"schemaVersion":2,"sensitiveMode":true,"sensitiveMode":false}""",token);
        Assert.Equal("PRIVACY_BLOCKED",Assert.Throws<AutomationFault>(()=>p.Policy.EnsureActive(grant)).Code);
    }

    [Fact]
    public void ExplicitMonitorRelativeNegativeCoordinatesAndBadCliArguments()
    {
        PixelRect area=new(-1920,0,1920,1080);
        DisplayInfo[] screens=[new(1,"SECOND",area,area,false)];
        var req=new DesktopRequest("capture_region",Guid.NewGuid(),false,"out.png",X:-1890,Y:25,Width:200,Height:180);
        var expected=new PixelRect(-1890,25,200,180);
        Assert.Equal(expected,DesktopApproval.ResolveRegion(req,screens));
        Assert.Equal(expected,DesktopApproval.ResolveRegion(req with{Monitor="SECOND",X=30},screens));
        Assert.Throws<AutomationFault>(()=>DesktopApproval.ResolveRegion(req with{Monitor="REMOVED"},screens));
        Assert.Throws<AutomationFault>(()=>DesktopApproval.ResolveRegion(req with{X=0},screens));
        Assert.Throws<ArgumentException>(()=>SnapFusion.Cli.Program.Arguments(["ocr_image","--image","a.png","--image","b.png"]));
        var tool=LocalTools.Catalog.Single(t=>t.Name=="capture_region");
        var parsed=LocalTools.Parse(tool,SnapFusion.Cli.Program.Arguments(["capture_region","--x","-56","--y","-31","--width","40","--height","25","--output","x.png"]));
        Assert.Equal(-56,parsed.X);
        Assert.Throws<AutomationFault>(()=>LocalTools.Parse(tool,Request("""{"output":"a.png","x":1,"x":5,"width":3,"height":3,"y":0}""")));
    }

    [Fact]
    public async Task StdioNegotiatesListsInvokesAndHonoursRevocationWithoutDesktopPermission()
    {
        using var p=new Profile();
        var token=TestContext.Current.CancellationToken;
        await p.Grant(token);p.Seed();
        string id="SnapFusion.Test."+Guid.NewGuid().ToString("N");
        // Stdin reaches EOF independently of stdout. A shared duplex stream closes
        // both ends when the sender exits, racing the final flush of the response.
        const PipeOptions options=PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly;
        using var server=new NamedPipeServerStream(id,PipeDirection.In,1,PipeTransmissionMode.Byte,options);
        using var client=new NamedPipeClientStream(".",id,PipeDirection.Out,options);
        using var replyServer=new NamedPipeServerStream(id+".out",PipeDirection.Out,1,PipeTransmissionMode.Byte,options);
        using var receiver=new NamedPipeClientStream(".",id+".out",PipeDirection.In,options);
        var wait=Task.WhenAll(server.WaitForConnectionAsync(token),replyServer.WaitForConnectionAsync(token));
        await Task.WhenAll(client.ConnectAsync(3000,token),receiver.ConnectAsync(3000,token),wait);
        using var input=new StreamWriter(client,new UTF8Encoding(false),leaveOpen:false){AutoFlush=true};
        using var output=new StreamReader(receiver,Encoding.UTF8,leaveOpen:true);
        using var responses=new StreamWriter(replyServer,new UTF8Encoding(false),leaveOpen:true){AutoFlush=true};
        var mcp=new McpHost(p.Host,server,responses,false);
        var pending=mcp.RunAsync(token);
        async Task<JsonElement> Line(string text)
        {
            await input.WriteLineAsync(text);
            return Request((await output.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(20),token))!);
        }
        var early=await Line("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        Assert.Equal(-32002,early.GetProperty("error").GetProperty("code").GetInt32());
        var init=await Line("""{"jsonrpc":"2.0","id":"i","method":"initialize","params":{"protocolVersion":"2025-11-25","clientInfo":{"name":"untrusted"}}}""");
        Assert.Equal("2025-11-25",init.GetProperty("result").GetProperty("protocolVersion").GetString());
        await input.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var list=await Line("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        Assert.Equal(3,list.GetProperty("result").GetProperty("tools").GetArrayLength());
        var work=await Line("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"compare_images","arguments":{"before":"before.png","after":"after.png","output":"mcp.png"}}}""");
        Assert.False(work.GetProperty("result").GetProperty("isError").GetBoolean(),work.ToString());
        Assert.True(File.Exists(Path.Combine(p.Folder,"mcp.png")));
        p.Policy.Store([]);
        var denied=await Line("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"ocr_image","arguments":{"image":"after.png"}}}""");
        Assert.Equal("ACCESS_DENIED",denied.GetProperty("result").GetProperty("structuredContent").GetProperty("error").GetString());
        var invalid=await Line(new string('x',65537));
        Assert.Equal(-32700,invalid.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal(5,(await Line("""{"jsonrpc":"2.0","id":5,"method":"ping"}""")).GetProperty("id").GetInt32());
        input.Dispose();
        await pending.WaitAsync(TimeSpan.FromSeconds(5),token);
    }

    [Fact]
    public void WindowsAreOnlySelectedByTheGrantThatRequestedThemAndExpireInOneMinute()
    {
        using var p=new Profile();
        var selector=new DesktopApproval(p.Policy,()=>false);
        var id=Guid.NewGuid();
        PixelRect bounds=new(-700,60,222,97);
        var token=selector.Issue(id,531,471,bounds,123);
        Assert.Throws<AutomationFault>(()=>selector.Consume(Guid.NewGuid(),token,400));
        var valid=selector.Consume(id,token,500);
        Assert.Equal((nint)531,valid.Handle);
        Assert.Equal(bounds,valid.Bounds);
        Assert.Throws<AutomationFault>(()=>selector.Consume(id,token,501));
        var old=selector.Issue(id,532,471,bounds,600);
        var current=selector.Issue(id,533,471,bounds,700);
        Assert.Throws<AutomationFault>(()=>selector.Consume(id,old,800));
        Assert.Throws<AutomationFault>(()=>selector.Consume(id,current,60700));
    }

    [Fact]
    public async Task FileTypeMustMatchContentsAndRegularComparisonFileNamesStayValid()
    {
        var token=TestContext.Current.CancellationToken;
        using var p=new Profile();
        var grant=await p.Grant(token);
        p.Seed();
        File.Copy(Path.Combine(p.Folder,"before.png"),Path.Combine(p.Folder,"wrong.bmp"));
        var file=new AutomationFiles(p.Policy,grant);
        Assert.Equal("comp.png",AutomationFiles.FileName("comp.png",".png"));
        Assert.Equal("INVALID_IMAGE",(await Assert.ThrowsAsync<AutomationFault>(()=>file.ReadAsync("wrong.bmp",token))).Code);
    }

    [Fact]
    public async Task CancellationDoesNotPublishAnImageOrZip()
    {
        using var p=new Profile();
        await p.Grant(TestContext.Current.CancellationToken);p.Seed();
        var result=await p.Host.InvokeAsync("export_evidence",Value(new{image="before.png",caseId="C101",output="out.zip"}),false,new(true));
        Assert.Equal("CANCELLED",result.Error);
        Assert.False(File.Exists(Path.Combine(p.Folder,"out.zip")));
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] private static extern bool CreateHardLink(string path,string existing,nint security);
}
