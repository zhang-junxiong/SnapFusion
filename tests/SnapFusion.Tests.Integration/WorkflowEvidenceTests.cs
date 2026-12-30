using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;
using SnapFusion.App.Diagnostics;
using SnapFusion.App.Services;
using SnapFusion.Compare;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class WorkflowEvidenceTests
{
    private static BitmapSource Fixture(bool changed=false)
    {
        var pixels=new byte[256*144*4];
        Array.Fill(pixels,(byte)255);
        if (changed)
        {
            for(int y=0;y<20;y++)Array.Clear(pixels,y*1024,20*4);
            for(int y=50;y<58;y++)Array.Clear(pixels,y*1024+128,12*4);
        }
        var bitmap=BitmapSource.Create(256,144,96,96,PixelFormats.Bgra32,null,pixels,1024);
        bitmap.Freeze();
        return bitmap;
    }

    [Fact]
    public void PreservesAmbiguousCodesAndDoesNotInventText()
    {
        var box=new Int32Rect(31,47,120,33);
        var ocr=EvidenceAnalysis.Describe([new("C0027831",box),new("0×80070005",box),new("001230",box)]);
        Assert.Equal("REVIEW",ocr.Status);
        Assert.Equal(new[]{"C0027831","0×80070005","001230"},ocr.Codes);
        Assert.Contains("CHECK_HEX_GLYPH",ocr.Lines[1].Warnings);
        Assert.Equal(new ComparisonRegion(31,47,120,33),ocr.Lines[0].Bounds);
        Assert.Equal("EMPTY",EvidenceAnalysis.Describe([]).Status);
        Assert.Equal("REVIEW",EvidenceAnalysis.Describe([new("missing",null)]).Status);
    }

    [Theory]
    [InlineData("people@example.test","email")]
    [InlineData(@"C:\users\test\x.png","path")]
    [InlineData("序列号 AX12345678","serial")]
    [InlineData("S/N: 123456","serial")]
    [InlineData("访问密码：abcdef","secret")]
    [InlineData("138 0000 0000","phone")]
    public void SensitiveValuesAreNotSuggestedAsErrorCodes(string text,string kind)
    {
        var ocr=EvidenceAnalysis.Describe([new(text,new(1,1,30,10))]);
        Assert.Contains(kind,ocr.Lines.Single().Sensitive);
        Assert.Empty(ocr.Codes);
    }

    [Fact]
    public void MaskBurnsOpaquePixelsWithoutTouchingTheSource()
    {
        var initial=Fixture();
        var token=TestContext.Current.CancellationToken;
        var masked=EvidenceAnalysis.Mask(initial,[new(20,20,20,20)],token);
        byte[] Pixel(BitmapSource b,int x)
        {
            var data=new byte[4];b.CopyPixels(new Int32Rect(x,20,1,1),data,4,0);return data;
        }
        Assert.Equal(new byte[]{32,32,32,255},Pixel(masked,16));
        Assert.Equal(new byte[]{32,32,32,255},Pixel(masked,39));
        Assert.Equal(new byte[]{255,255,255,255},Pixel(initial,24));
        Assert.Equal(Pixel(initial,15),Pixel(masked,15));
        Assert.Throws<ArgumentException>(()=>EvidenceAnalysis.Mask(initial,[new(-1,1,2,3)],token));
    }

    [Fact]
    public async Task WorkerAndBundleKeepTheOriginalCountsReviewStatusAndAllPayloadHashes()
    {
        var token=TestContext.Current.CancellationToken;
        var first=Fixture();var last=Fixture(true);
        var diff=await EvidenceAnalysis.CompareAsync(first,last,[new(0,0,20,20)],0,token);
        Assert.Equal("DIFFERENT",diff.Status);
        Assert.Equal(96,diff.Metrics.ChangedPixels);
        Assert.Equal(36464,diff.Metrics.ComparedPixels);
        var empty=await EvidenceAnalysis.CompareAsync(first,last,[new(0,0,256,144)],0,token);
        Assert.Equal("NO_COMPARABLE_PIXELS",empty.Status);
        var noText=EvidenceAnalysis.Describe([]);
        var bundle=new EvidenceBundle("C0027831",last,noText,first,diff);
        Assert.Contains("无法判断",(bundle with {Comparison=empty}).Draft());
        string folder=Directory.CreateTempSubdirectory("SnapFusion-test-case-").FullName;
        try
        {
            string path=Path.Combine(folder,"sample.zip");
            await bundle.SaveAsync(path,token);
            var original=await File.ReadAllBytesAsync(path,token);
            await Assert.ThrowsAsync<IOException>(()=>bundle.SaveAsync(path,token));
            Assert.Equal(original,await File.ReadAllBytesAsync(path,token));
            using var zip=ZipFile.OpenRead(path);
            Assert.Equal(7,zip.Entries.Count);
            using var entry=(await zip.GetEntry("manifest.json")!.OpenAsync(token));
            using var doc=await JsonDocument.ParseAsync(entry,cancellationToken:token);
            var manifest=doc.RootElement;
            Assert.Equal("C0027831",manifest.GetProperty("caseId").GetString());
            Assert.Equal("REVIEW",manifest.GetProperty("disposition").GetString());
            Assert.Equal("EMPTY",manifest.GetProperty("ocrStatus").GetString());
            Assert.Equal("DIFFERENT",manifest.GetProperty("comparisonStatus").GetString());
            Assert.Equal(6,manifest.GetProperty("files").GetArrayLength());
            foreach(var item in manifest.GetProperty("files").EnumerateArray())
            {
                var file=zip.GetEntry(item.GetProperty("name").GetString()!)!;
                using var content=await file.OpenAsync(token);
                Assert.Equal(file.Length,item.GetProperty("bytes").GetInt64());
                Assert.Equal(Convert.ToHexString(await SHA256.HashDataAsync(content,token)),item.GetProperty("sha256").GetString());
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>bundle.SaveAsync(Path.Combine(folder,"cancel.zip"),new(true)));
            Assert.Single(Directory.GetFiles(folder));
        }
        finally {Directory.Delete(folder,true);}
    }

    [Fact]
    public Task PublishedLocalOcrReturnsCoordinatesAndTheActualUiExposesEveryPreset() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token,_) =>
        {
            var image=M4Probe.Fixture();
            var text=await EvidenceAnalysis.ReadAsync(image,token);
            Assert.Contains(text.Lines,l=>l.Bounds is not null && l.Text.Contains("2026"));
            var window=new WorkflowWindow(image,token);
            T Get<T>(string key)=>(T)typeof(WorkflowWindow).GetField(key,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window)!;
            try
            {
                var choices=Get<ComboBox>("choice");
                Assert.Equal(5,choices.Items.Count);
                for(int i=0;i<choices.Items.Count;i++)
                {
                    choices.SelectedIndex=i;
                    var root=(FrameworkElement)window.Content;
                    root.Measure(new Size(670,420));root.Arrange(new Rect(0,0,670,420));
                    Assert.False(Get<Button>("commit").IsEnabled);
                    Assert.Equal(image,Get<Image>("preview").Source);
                    Assert.True(Get<Button>("run").IsEnabled);
                }
            }
            finally {window.Close();}
        }, TestContext.Current.CancellationToken,null);
}
