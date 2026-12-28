using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SnapFusion.Editor;

namespace SnapFusion.Tests.Integration;

public sealed class PrivacyCompositionTests
{
    [Fact]
    public Task CachedPreviewPatchesRespectLaterEditsAndExportPresentation() => Sta(() =>
    {
        var source = Solid(Colors.Red);
        var service = new AnnotationRenderService(source);
        var document = new AnnotationDocument(64, 48);
        var cover = Cover();
        document.Add(cover);
        document.Add(Mask(AnnotationKind.Blur));
        var token = TestContext.Current.CancellationToken;
        void CheckExport()
        {
            var expected = new AnnotationRenderer(source).Render(document);
            var actual = service.ExportAsync(document, token).GetAwaiter().GetResult();
            Assert.Equal(expected.PixelWidth, actual.PixelWidth);
            Assert.Equal(expected.PixelHeight, actual.PixelHeight);
            Assert.Equal(Pixels(expected), Pixels(actual));
        }
        service.PreviewSourceAsync(document).GetAwaiter().GetResult();
        CheckExport();
        document.Delete(cover.Id); CheckExport();
        document.Undo(); CheckExport();
        document.SetPresentation(new ImagePresentation { Crop = new(18, 14, 28, 20), QuarterTurns = 1 });
        service.PreviewSourceAsync(document).GetAwaiter().GetResult();
        CheckExport();
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    public Task LaterMaskCannotSampleBehindOpaqueSmudge(AnnotationKind kind)=>Sta(()=>
    {
        var first=Solid(Colors.Red);var second=Solid(Colors.Lime);
        var document=new AnnotationDocument(64,48);document.Add(Cover());document.Add(Mask(kind));
        byte[] a=Pixels(new AnnotationRenderer(first).Render(document)),b=Pixels(new AnnotationRenderer(second).Render(document));
        Assert.Equal(a,b);AssertRegion(a,new byte[]{0x56,0x34,0x12,255});
        Assert.Equal(new byte[]{0,0,255,255},Pixels(first)[..4]);Assert.Equal(new byte[]{0,255,0,255},Pixels(second)[..4]);
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    public Task UnderlyingEditsUndoRedoAndDeletionInvalidateMaskCache(AnnotationKind kind)=>Sta(()=>
    {
        var renderer=new AnnotationRenderer(Solid(Colors.Red));var document=new AnnotationDocument(64,48);var cover=Cover();document.Add(cover);document.Add(Mask(kind));
        AssertRegion(Pixels(renderer.Render(document)),new byte[]{0x56,0x34,0x12,255});
        document.Replace(cover with{Color="#ABCDEF"});AssertRegion(Pixels(renderer.Render(document)),new byte[]{0xEF,0xCD,0xAB,255});
        document.Undo();AssertRegion(Pixels(renderer.Render(document)),new byte[]{0x56,0x34,0x12,255});
        document.Redo();AssertRegion(Pixels(renderer.Render(document)),new byte[]{0xEF,0xCD,0xAB,255});
        document.Delete(cover.Id);AssertRegion(Pixels(renderer.Render(document)),new byte[]{0,0,255,255});
        document.Undo();AssertRegion(Pixels(renderer.Render(document)),new byte[]{0xEF,0xCD,0xAB,255});
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic,AnnotationKind.Blur)]
    [InlineData(AnnotationKind.Blur,AnnotationKind.Mosaic)]
    public Task OverlappingMasksMatchApplyingSecondMaskToAlreadyFlattenedFirst(AnnotationKind first,AnnotationKind second)=>Sta(()=>
    {
        byte[] pixels=new byte[64*48*4];for(int y=0;y<48;y++)for(int x=0;x<64;x++){int i=(y*64+x)*4;pixels[i]=(byte)(x<32?0:255);pixels[i+2]=(byte)(x<32?255:0);pixels[i+3]=255;}
        var image=BitmapSource.Create(64,48,96,96,PixelFormats.Bgra32,null,pixels,256);image.Freeze();var renderer=new AnnotationRenderer(image);var document=new AnnotationDocument(64,48);
        document.Add(new AnnotationObject{Kind=first,Bounds=new(0,0,64,48),StrokeWidth=24});var flattened=renderer.Render(document);var next=Mask(second);document.Add(next);
        var expected=new AnnotationDocument(64,48);expected.Add(next);
        Assert.Equal(Pixels(new AnnotationRenderer(flattened).Render(expected)),Pixels(renderer.Render(document)));
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    public Task CropAndAllRotationsKeepLaterMaskIndependentOfHiddenSource(AnnotationKind kind)=>Sta(()=>
    {
        var a=new AnnotationRenderer(Solid(Colors.Red));var b=new AnnotationRenderer(Solid(Colors.Lime));var document=new AnnotationDocument(64,48);document.Add(Cover());document.Add(Mask(kind));
        for(int turn=0;turn<4;turn++)
        {
            document.SetPresentation(new ImagePresentation{Crop=new(18,14,28,20),QuarterTurns=turn});
            var result=a.Render(document);Assert.Equal(Pixels(result),Pixels(b.Render(document)));
            using var stream=new System.IO.MemoryStream();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(result));encoder.Save(stream);stream.Position=0;
            var decoded=new PngBitmapDecoder(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];Assert.Equal(Pixels(result),Pixels(decoded));
        }
    });

    [Theory]
    [InlineData(AnnotationKind.Mosaic)]
    [InlineData(AnnotationKind.Blur)]
    public Task MaskDoesNotRevealInvisibleRgbStoredInTransparentSource(AnnotationKind kind)=>Sta(()=>
    {
        var a=Solid(Color.FromArgb(0,255,0,0));var b=Solid(Color.FromArgb(0,0,255,0));var document=new AnnotationDocument(64,48);document.Add(Mask(kind));
        byte[] first=Pixels(new AnnotationRenderer(a).Render(document));Assert.Equal(first,Pixels(new AnnotationRenderer(b).Render(document)));
        AssertRegion(first,new byte[]{0,0,0,255});Assert.Equal(0,first[3]);Assert.Equal(new byte[]{0,0,255,0},Pixels(a)[..4]);
    });

    [Fact]
    public Task StaleAsyncPreviewFrameCannotShowContentAfterANewMaskIsAdded()=>Sta(()=>
    {
        var source=Pattern(320,240);
        var renderer=new AnnotationRenderer(source);
        int calls=0;
        using var firstReturned=new ManualResetEventSlim();
        using var secondEntered=new ManualResetEventSlim();
        using var releaseSecond=new ManualResetEventSlim();
        var preview=new AnnotationPreviewRenderer(source,(document,draft,replaced,token)=>
        {
            int call=Interlocked.Increment(ref calls);
            if(call==1){var drawing=renderer.PrepareDrawing(document,draft,replaced,CancellationToken.None);firstReturned.Set();return drawing;}
            if(call==2){secondEntered.Set();releaseSecond.Wait(TimeSpan.FromSeconds(15));}
            return renderer.PrepareDrawing(document,draft,replaced,CancellationToken.None);
        });
        var view=new EditorView(source,preview);
        var surface=(EditorSurface)typeof(EditorView).GetField("surface",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(view)!;
        var magnify=new AnnotationObject{Kind=AnnotationKind.Magnify,Bounds=new(0,0,320,240)};
        view.Document.Add(magnify);
        try
        {
            Capture(surface);
            var staleCompletion=surface.PreviewReady;
            Assert.True(firstReturned.Wait(TimeSpan.FromSeconds(5)),"The first asynchronous preview render must start.");
            // The worker releases RasterSlot only after publishing the completed drawing.
            // Do not pump this dispatcher: the completed old drawing must still await UI commit.
            Assert.True(AnnotationRenderThread.RasterSlot.Wait(TimeSpan.FromSeconds(5)),"First render did not publish completion.");
            AnnotationRenderThread.RasterSlot.Release();
            Assert.False(staleCompletion.IsCompleted);
            view.Document.Delete(magnify.Id);
            view.Document.Add(new AnnotationObject{Kind=AnnotationKind.Mosaic,Bounds=new(0,0,320,240),StrokeWidth=8});
            Capture(surface);
            PumpUntil(()=>secondEntered.IsSet && staleCompletion.IsCompleted,5000,"old UI commit drained while masked render is blocked");
            byte[] stale=Pixels(Capture(surface));
            for(int y=16;y<224;y++)for(int x=16;x<304;x++) AssertPlaceholder(stale,x,y);
            releaseSecond.Set();
            PumpUntil(()=>!surface.IsPreviewPending,10000,"masked preview commit");
            byte[] final=Pixels(Capture(surface));
            byte[] expected=Pixels(renderer.Render(view.Document));
            Assert.False(surface.HasPreviewError);
            for(int y=16;y<224;y++)for(int x=16;x<304;x++)
                Assert.Equal(expected.AsSpan((y*320+x)*4,4).ToArray(),final.AsSpan((y*320+x)*4,4).ToArray());
            Assert.False(final.AsSpan((120*320+160)*4,4).SequenceEqual(new byte[]{0x4F,0x4F,0x2F,255}));
        }
        finally
        {
            releaseSecond.Set();
            surface.CancelPreview();
            Assert.True(AnnotationRenderThread.RasterSlot.Wait(TimeSpan.FromSeconds(5)),"Preview worker did not release the raster slot.");
            AnnotationRenderThread.RasterSlot.Release();
        }
    });

    [Fact]
    public Task PreviewWaitStopsWhenItsConditionNeverBecomesTrue()=>Sta(()=>
        Assert.Throws<Xunit.Sdk.TrueException>(()=>PumpUntil(()=>false,30,"deliberately unreachable condition")));


    private static BitmapSource Pattern(int width,int height)
    {
        byte[] pixels=new byte[width*height*4];
        for(int y=0;y<height;y++)for(int x=0;x<width;x++)
        {int i=(y*width+x)*4;pixels[i]=(byte)(x<width/2?20:235);pixels[i+1]=(byte)(y%2==0?40:220);pixels[i+2]=(byte)((x+y)%2==0?10:245);pixels[i+3]=255;}
        var image=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);image.Freeze();return image;
    }
    private static BitmapSource Capture(EditorSurface surface)
    {
        surface.Measure(new System.Windows.Size(320,240));surface.Arrange(new System.Windows.Rect(0,0,320,240));surface.UpdateLayout();
        var bitmap=new RenderTargetBitmap(320,240,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);bitmap.Freeze();return bitmap;
    }
    private static void AssertPlaceholder(byte[] pixels,int x,int y)=>
        Assert.Equal(new byte[]{0x4F,0x4F,0x2F,255},pixels.AsSpan((y*320+x)*4,4).ToArray());
    private static void PumpUntil(Func<bool> condition,int timeoutMilliseconds,string reason)
    {
        var frame=new System.Windows.Threading.DispatcherFrame();
        var check=new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(10)};
        var stopwatch=System.Diagnostics.Stopwatch.StartNew();
        check.Tick+=(_,_)=>{if(condition() || stopwatch.ElapsedMilliseconds>=timeoutMilliseconds){frame.Continue=false;check.Stop();}};
        check.Start();
        try { System.Windows.Threading.Dispatcher.PushFrame(frame); }
        finally { check.Stop(); }
        Assert.True(condition(),$"Timed out waiting for {reason} ({stopwatch.ElapsedMilliseconds} ms).");
    }

    private static AnnotationObject Cover()=>new(){Kind=AnnotationKind.Smudge,Bounds=new(0,23,64,1),Color="#123456",StrokeWidth=64,Points=[new(0,.5),new(1,.5)]};
    private static AnnotationObject Mask(AnnotationKind kind)=>new(){Kind=kind,Bounds=new(16.25,12.25,31.5,23.5),StrokeWidth=3};
    private static BitmapSource Solid(Color color)
    {byte[] p=new byte[64*48*4];for(int i=0;i<p.Length;i+=4){p[i]=color.B;p[i+1]=color.G;p[i+2]=color.R;p[i+3]=color.A;}var image=BitmapSource.Create(64,48,96,96,PixelFormats.Bgra32,null,p,256);image.Freeze();return image;}
    private static byte[] Pixels(BitmapSource image)
    {var source=image.Format==PixelFormats.Bgra32?image:new FormatConvertedBitmap(image,PixelFormats.Bgra32,null,0);byte[] p=new byte[source.PixelWidth*source.PixelHeight*4];source.CopyPixels(p,source.PixelWidth*4,0);return p;}
    private static void AssertRegion(byte[] pixels,byte[] expected)
    {for(int y=12;y<36;y++)for(int x=16;x<48;x++)Assert.Equal(expected,pixels.AsSpan((y*64+x)*4,4).ToArray());}
    private static async Task Sta(Action action)
    {
        var done=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread=new Thread(()=>{try{try{action();}finally{Dispatcher.CurrentDispatcher.InvokeShutdown();}done.SetResult();}catch(Exception ex){done.SetException(ex);}}){IsBackground=true};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();await done.Task.WaitAsync(TimeSpan.FromSeconds(30),TestContext.Current.CancellationToken);
    }
}
