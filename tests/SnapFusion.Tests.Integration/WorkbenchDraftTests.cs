using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapFusion.App;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class WorkbenchDraftTests
{
    private static BitmapSource Sample(int width=90,int height=62)
    {
        var img=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,new byte[width*height*4],width*4);
        img.Freeze();
        return img;
    }

    [Fact]
    public Task SwitchingRetainsIndependentUndoRedoAndSaveStates()=>
        G02TestSupport.RunOnStaDispatcherAsync(async(token,_) =>
        {
            var app=new WorkbenchWindow(false){ShowActivated=false};
            try
            {
                app.Show();
                app.SetImage(Sample());
                var a=app.Editor!;
                a.Document.RotateClockwise();
                Assert.False(app.ConfirmReplace(()=>false));
                Assert.True(app.EnableDrafts());
                Assert.True(app.ConfirmReplace(()=>false));
                app.SetImage(Sample(110,68),kind:"file");
                var b=app.Editor!;
                Assert.Equal(2,app.DraftCount);
                Assert.False(b.Document.CanUndo);
                b.Document.RotateClockwise();
                Assert.True(app.SwitchDraft(1));
                Assert.Same(a,app.Editor);
                a.Document.Undo();
                Assert.True(a.Document.CanRedo);
                Assert.True(app.SwitchDraft(2));
                Assert.Same(b,app.Editor);
                Assert.True(b.Document.CanUndo);
                Assert.False(b.Document.CanRedo);
                Assert.False(app.CloseDraft(1,()=>false));
                Assert.Equal(2,app.DraftCount);
                await app.SaveCurrentAsync((image,ct)=>
                {
                    Assert.False(app.SwitchDraft(1));
                    Assert.Equal(68,image.PixelWidth);
                    return Task.FromResult(true);
                }).WaitAsync(token);
                Assert.True(app.CloseDraft(2,()=>throw new InvalidOperationException("saved")));
                Assert.Same(a,app.Editor);
                Assert.True(a.Document.CanRedo);
                Assert.True(app.CloseDraft(1,()=>false));
                Assert.Equal(0,app.DraftCount);
                Assert.Same(a,app.Editor);
            }
            finally{app.Close();}
        },TestContext.Current.CancellationToken,null);

    [Fact]
    public Task TwoViewsOfOneHistoryEntryDoNotShareAnOutputIdentity()=>
        G02TestSupport.RunOnStaDispatcherAsync((_,_)=>
        {
            var app=new WorkbenchWindow(false);
            try
            {
                var original=Guid.NewGuid();
                Guid Current()=>(Guid)typeof(WorkbenchWindow).GetField("captureSessionId",
                    System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!.GetValue(app)!;
                app.SetImage(Sample(),kind:"other",sessionId:original);
                Assert.True(app.EnableDrafts());
                app.SetImage(Sample(),kind:"other",sessionId:original);
                Assert.NotEqual(original,Current());
                Assert.True(app.SwitchDraft(1));
                Assert.Equal(original,Current());
            }
            finally {app.Close();}
            return Task.CompletedTask;
        },TestContext.Current.CancellationToken,null);

    [Fact]
    public Task LimitNeverSilentlyDiscardsADocumentAndRefusesStaleCloseApproval()=>
        G02TestSupport.RunOnStaDispatcherAsync((_,_)=>
        {
            var app=new WorkbenchWindow(false);
            try
            {
                app.SetImage(Sample());
                Assert.True(app.EnableDrafts());
                for(int i=1;i<WorkbenchWindow.DocumentLimit;i++)app.SetImage(Sample());
                var last=app.Editor!;
                Assert.Throws<InvalidOperationException>(()=>app.SetImage(Sample()));
                Assert.Same(last,app.Editor);
                Assert.False(app.CloseDraft(app.ActiveDraft,()=>{last.Document.RotateClockwise();return true;}));
                Assert.Equal(WorkbenchWindow.DocumentLimit,app.DraftCount);
                Assert.True(app.CloseDraft(1,()=>true));
                app.SetImage(Sample());
                Assert.Equal(WorkbenchWindow.DocumentLimit,app.DraftCount);
            }
            finally{app.Close();}
            return Task.CompletedTask;
        },TestContext.Current.CancellationToken,null);
}
