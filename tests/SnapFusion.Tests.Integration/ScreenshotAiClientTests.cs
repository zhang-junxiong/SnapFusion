using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class ScreenshotAiClientTests
{
    private const string FakeKey = "test-only-never-a-credential";
    // Two different valid, local 1 x 1 PNGs; no desktop is captured.
    private static readonly byte[] A = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGPganwPAAITAXtKAbSgAAAAAElFTkSuQmCC");
    private static readonly byte[] B = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAAAAAA6fptVAAAACklEQVR4nGNgAAAAAgABSK+kcQAAAABJRU5ErkJggg==");

    [Fact]
    public async Task ComparisonSendsOnlyTheConfirmedBeforeAndAfterPNGsToOfficialEndpoint()
    {
        using var transport = new HttpClient(new Fake(async (req, ct) =>
        {
            Assert.Equal(HttpMethod.Post,req.Method);
            Assert.Equal("https://api.openai.com/v1/responses",req.RequestUri?.AbsoluteUri);
            Assert.Equal(FakeKey,req.Headers.Authorization?.Parameter);
            using var body = JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            var root = body.RootElement;
            Assert.False(root.GetProperty("store").GetBoolean());
            Assert.Equal("gpt-4.1-mini",root.GetProperty("model").GetString());
            var format=root.GetProperty("text").GetProperty("format");
            Assert.True(format.GetProperty("strict").GetBoolean());
            Assert.False(format.GetProperty("schema").GetProperty("additionalProperties").GetBoolean());
            var content=root.GetProperty("input")[0].GetProperty("content");
            Assert.Equal(4,content.GetArrayLength());
            Assert.Contains("之前", content[0].GetProperty("text").GetString());
            Assert.Equal("data:image/png;base64,"+Convert.ToBase64String(A),content[1].GetProperty("image_url").GetString());
            Assert.Contains("当前", content[2].GetProperty("text").GetString());
            Assert.Equal("data:image/png;base64,"+Convert.ToBase64String(B),content[3].GetProperty("image_url").GetString());
            return Reply(new {changes=new[]{"版本变化"},unchanged=Array.Empty<string>(),uncertain=new[]{"底部遮挡"}});
        }));
        string text = await Run(transport, new(ScreenshotAiTask.Compare,CurrentPng:B,BeforePng:A));
        Assert.Contains("版本变化",text); Assert.Contains("底部遮挡",text);
    }

    [Fact]
    public async Task DraftQuotesAreLiteralLocalOcrEvidenceAndMissingFieldsStayInTheDraft()
    {
        using var transport=Replying(new {title="安装失败",observed=new[]{"显示错误对话框"},quotes=new[]{"0x89AF","0xBADC0DE"},
            missing=new[]{"请补充环境"}});
        string result=await Run(transport,new(ScreenshotAiTask.DefectDraft,A,Text:"Installer reported: 0x89AF"));
        Assert.Contains("0x89AF",result); Assert.DoesNotContain("0xBADC0DE",result);
        Assert.Contains("复现步骤：待补充",result);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TranslationSendsOnlyExplicitTextAndRequiresEveryProtectedField(bool drop)
    {
        string selected=@"Install C:\Tests\dev.sys --force (0xDEAD), v12.34.";
        using var transport=new HttpClient(new Fake(async (req,ct) =>
        {
            using var doc=JsonDocument.Parse(await req.Content!.ReadAsByteArrayAsync(ct));
            var blocks=doc.RootElement.GetProperty("input")[0].GetProperty("content");
            Assert.Equal(1,blocks.GetArrayLength());
            Assert.Equal("input_text",blocks[0].GetProperty("type").GetString());
            var masked=blocks[0].GetProperty("text").GetString()!;
            Assert.DoesNotContain("v12.34",masked);
            var tags=Regex.Matches(masked,@"\[\[SF[a-f0-9]+:[0-9]+\]\]").Select(m=>m.Value).ToArray();
            Assert.Equal(4,tags.Length);
            return Reply(new {translation="安装 "+string.Join(' ',drop?tags.Skip(1):tags)});
        }));
        if (drop)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Run(transport,new(ScreenshotAiTask.Translate,Text:selected)));
            return;
        }
        var text=await Run(transport,new(ScreenshotAiTask.Translate,Text:selected));
        foreach(var value in new[]{@"C:\Tests\dev.sys","--force","0xDEAD","v12.34"}) Assert.Contains(value,text);
        Assert.DoesNotContain("[[SF",text);
    }

    [Fact]
    public async Task TableRendersRectangularTsvNeutralizesExcelFormulasAndRetainsUnknowns()
    {
        using var transport=Replying(new {rows=new[]{new[]{"设备","值","备注"},new[]{"A","\t=1+1","[不清晰]"},
            new[]{"B","-3.25"},new[]{"C","\u200b＠SUM(1)","a\tb\r\nc"}}});
        string result=await Run(transport,new(ScreenshotAiTask.Table,A));
        Assert.Equal("设备\t值\t备注\r\nA\t' =1+1\t[不清晰]\r\nB\t-3.25\t\r\nC\t'\u200b＠SUM(1)\ta b  c",result);
    }

    [Fact]
    public async Task TsvQuotesCannotTurnIntoAFormulaOrSwallowTheNextField()
    {
        using var transport=Replying(new {rows=new[]{new[]{"\"=1+1\"", "  \"unclosed", "ok"}}});
        Assert.Equal("'\"=1+1\"\t'  \"unclosed\tok",await Run(transport,new(ScreenshotAiTask.Table,A)));
    }

    [Fact]
    public async Task WrongScopeOrOversizeInputCannotReachTransport()
    {
        int calls=0;
        using var transport=new HttpClient(new Fake((_,_)=>{calls++; throw new Xunit.Sdk.XunitException("Unexpected outbound message");}));
        foreach(var invalid in new ScreenshotAiInput[]{new(ScreenshotAiTask.Translate,A,Text:"hello"), new(ScreenshotAiTask.Compare,A),
            new(ScreenshotAiTask.Table,A,Text:"not authorized"),new(ScreenshotAiTask.Table,new byte[ScreenshotAiClient.MaxImageBytes + 1]),
            new(ScreenshotAiTask.Translate,Text:new string('x',16001)), new(ScreenshotAiTask.DefectDraft,new byte[]{42})})
            await Assert.ThrowsAsync<InvalidOperationException>(()=>Run(transport,invalid));
        Assert.Equal(0,calls);
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("refusal")]
    [InlineData("oversize")]
    [InlineData("redirect")]
    [InlineData("429")]
    [InlineData("badjson")]
    public async Task BadOrTruncatedRepliesNeverExposeResponseData(string kind)
    {
        const string secret="hidden-provider-output";
        using var transport=new HttpClient(new Fake((_,_) => Task.FromResult(kind switch
        {
            "incomplete"=>JsonResponse(new {status="incomplete",output=new[]{new {type="message",role="assistant",content=new[]{new {type="output_text",text=secret}}}}}),
            "refusal"=>JsonResponse(new {status="completed",output=new[]{new {type="message",role="assistant",content=new[]{new {type="refusal",refusal=secret}}}}}),
            "oversize"=>new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(new byte[1024*1024+1])},
            "redirect"=>new HttpResponseMessage(HttpStatusCode.TemporaryRedirect){Content=new StringContent(secret)},
            "429"=>new HttpResponseMessage(HttpStatusCode.TooManyRequests){Content=new StringContent(secret)},
            _=>new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(secret)}
        })));
        var err=await Assert.ThrowsAsync<InvalidOperationException>(()=>Run(transport,new(ScreenshotAiTask.DefectDraft,A)));
        Assert.DoesNotContain(secret,err.Message); Assert.DoesNotContain(FakeKey,err.Message);
    }

    [Fact]
    public async Task CancellationAndTimeoutDoNotRetryBillableRequests()
    {
        int sent=0;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var transport=new HttpClient(new Fake(async (_,ct)=>
        {
            Interlocked.Increment(ref sent); entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan,ct); return Reply(new {});
        }));
        using var userCancel=CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<string> work=Run(transport,new(ScreenshotAiTask.Table,A),userCancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken); userCancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>work);
        var timed=new ScreenshotAiClient(transport,TimeSpan.FromMilliseconds(100));
        var err=await Assert.ThrowsAsync<InvalidOperationException>(()=>timed.RunAsync(new(ScreenshotAiTask.Table,A),FakeKey,ScreenshotAiClient.DefaultModel,TestContext.Current.CancellationToken));
        Assert.Contains("超时",err.Message);Assert.Equal(2,sent);
    }

    private static Task<string> Run(HttpClient http,ScreenshotAiInput input,CancellationToken? ct=null) =>
        new ScreenshotAiClient(http,TimeSpan.FromSeconds(20)).RunAsync(input,FakeKey,ScreenshotAiClient.DefaultModel,ct??TestContext.Current.CancellationToken);
    private static HttpClient Replying(object result) => new(new Fake((_,_)=>Task.FromResult(Reply(result))));
    private static HttpResponseMessage Reply(object data) => JsonResponse(new { status="completed",output=new[]{
        new { type="message",role="assistant",content=new[]{new{type="output_text",text=JsonSerializer.Serialize(data)}}}}});
    private static HttpResponseMessage JsonResponse(object data)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(data),Encoding.UTF8,"application/json")};
    private sealed class Fake(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>send(request,cancellationToken);
    }
}
