using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using SnapFusion.App.Automation;
using SnapFusion.App.Services;

namespace SnapFusion.Cli;

internal static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding=new UTF8Encoding(false);
        using var cancel=new CancellationTokenSource();
        Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;cancel.Cancel();};
        var policy=new AutomationPermissions(AutomationPermissions.DefaultProfile);
        static string Caller()
        {
            try
            {
                using var proc=Process.GetCurrentProcess();
                return AutomationPermissions.CallerOf(proc);
            }
            catch(Exception e) when(e is not OutOfMemoryException){throw new AutomationFault("CALLER_UNAVAILABLE");}
        }
        var tools=new LocalTools(policy,Caller);
        if(args is ["--mcp"])
        {
            try
            {
                var grant=await policy.AuthorizeAsync(Caller(),true,cancel.Token);
                await new McpHost(tools,Console.OpenStandardInput(),Console.Out,grant.Capture).RunAsync(cancel.Token);
                return 0;
            }
            catch(AutomationFault e){Console.Error.WriteLine(e.Code);return 3;}
            catch(OperationCanceledException){return 4;}
            catch(Exception e) when(e is not OutOfMemoryException){Console.Error.WriteLine("MCP_UNAVAILABLE");return 6;}
        }
        ToolResult result;
        if(args is [] or ["--help"] or ["--describe"])
            result=new(true,new{version=EvidenceBundle.Version,schemaVersion=1,
                usage="SnapFusion.Cli.exe <tool> --image sample.png ... | <tool> --json <arguments> | --mcp",
                scope="Local approved folder. Use file names only. Configure the launcher in SnapFusion Settings.",
                tools=LocalTools.Catalog.Select(t=>t.Describe()).ToArray()});
        else
        {
            try {result=await tools.InvokeAsync(args[0],Arguments(args),false,cancel.Token);}
            catch(Exception e) when(e is not OutOfMemoryException) {result=new(false,Error:"INVALID_REQUEST");}
        }
        Console.WriteLine(JsonSerializer.Serialize(result,LocalTools.Json));
        return result.Exit;
    }

    internal static JsonElement Arguments(string[] args)
    {
        if(args.Length is 0 or >85 || args.Sum(s=>s.Length)>65536)throw new ArgumentException();
        if(args is [_, "--json", var json])return JsonSerializer.Deserialize<JsonElement>(json,LocalTools.Json);
        var values=new Dictionary<string,object>(StringComparer.Ordinal);
        var ignored=new List<object>();
        int Number(string s)=>int.Parse(s,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture);
        for(int i=1;i<args.Length;i+=2)
        {
            if(i+1>=args.Length || !args[i].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException();
            string key=args[i][2..] switch
            {
                "case-id"=>"caseId","window-id"=>"windowId","timeout-ms"=>"timeoutMs","delay-ms"=>"delayMs",
                var k=>k
            };
            string value=args[i+1];
            if(key=="ignore")
            {
                var box=value.Split(',').Select(Number).ToArray();
                if(box.Length!=4)throw new ArgumentException();
                ignored.Add(new{x=box[0],y=box[1],width=box[2],height=box[3]});
            }
            else values.Add(key,key is "threshold" or "x" or "y" or "width" or "height" or "timeoutMs" or "delayMs" ? Number(value) : value);
        }
        if(ignored.Count>0)values.Add("ignore",ignored);
        return JsonSerializer.SerializeToElement(values,LocalTools.Json);
    }
}
