using System.Reflection;
using System.Windows.Input;
using System.IO;
using SnapFusion.App;
using SnapFusion.App.Services;
using SnapFusion.Core.Capture;
using SnapFusion.Core.Geometry;
using SnapFusion.Core.Windows;

namespace SnapFusion.Tests.Integration;

[Collection("desktop-fixtures")]
public sealed class WindowSelectionResponsivenessTests
{
    private static readonly PixelPoint PointA = new(70, 60);
    private static readonly WindowCandidate AppA = new(91, new(0, 0, 220, 180), false);
    private static readonly WindowCandidate ChildA = new(92, new(50, 40, 80, 55), true);
    private static readonly PixelRect AccessibleButton = new(62, 54, 32, 15);
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task UncachedClickNeverBlocksInputAndCommitsAtTheReleasedCoordinate(bool moveBeforeReply) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            int uiThread = Environment.CurrentManagedThreadId;
            var entered = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var overlay = Window(_ =>
            {
                entered.TrySetResult(Environment.CurrentManagedThreadId);
                gate.Task.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult();
                return [ChildA, AppA];
            });
            try
            {
                Run(overlay, "RequestWindowSelection", false);
                Assert.NotEqual(uiThread, await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token));
                Assert.Null(overlay.SelectedBounds);
                if (moveBeforeReply) Run(overlay, "UpdatePointerPosition", new PixelPoint(180, 140));
                gate.TrySetResult();
                await G02TestSupport.UntilAsync(() => !Field<bool>(overlay, "queryPending"), token);
                Assert.Equal<PixelRect?>(AppA.Bounds, overlay.SelectedBounds);
                Assert.Equal(new[] { ChildA, AppA }, overlay.CandidateSnapshot);
            }
            finally { gate.TrySetResult(); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Theory]
    [InlineData("success")]
    [InlineData("provider-unavailable")]
    [InlineData("window-changed")]
    [InlineData("pointer-moved")]
    [InlineData("timeout")]
    public Task ExplicitFineSelectionChecksBoundsRootAndDeadline(string outcome) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var root = AppA;
            var overlay = Window(_ => [root]);
            var reply = new TaskCompletionSource<IReadOnlyList<PixelRect>>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken providerToken = default;
            int requests = 0;
            overlay.FineLookup = (window, point, ct) =>
            {
                Assert.Equal(AppA, window);
                Assert.Equal(PointA, point);
                providerToken = ct; requests++;
                return reply.Task;
            };
            try
            {
                Run(overlay, "ApplyCandidates", new WindowCandidate[] { ChildA, AppA }, PointA);
                Assert.Equal(AppA, overlay.CandidateSnapshot[overlay.CandidateIndex]);
                Assert.Equal(0, requests);
                Run(overlay, "RequestFinePick");
                Run(overlay, "RequestFinePick");
                Assert.Equal(1, requests);
                if (outcome == "window-changed") root = AppA with { Handle = (nint)101 };
                if (outcome == "pointer-moved")
                {
                    Run(overlay, "UpdatePointerPosition", new PixelPoint(75, 63));
                    Assert.True(providerToken.IsCancellationRequested);
                }
                if (outcome != "timeout")
                    reply.TrySetResult(outcome == "provider-unavailable" ? [] :
                        [new PixelRect(100, 100, 10, 10), AccessibleButton, AccessibleButton]);
                await G02TestSupport.UntilAsync(() => Field<CancellationTokenSource?>(overlay, "fineLookup") is null, token);
                if (outcome == "success")
                {
                    Assert.Equal(AccessibleButton, overlay.CandidateSnapshot[overlay.CandidateIndex].Bounds);
                    Assert.Single(overlay.CandidateSnapshot, c => c.Bounds == AccessibleButton);
                    Run(overlay, "RequestWindowSelection", false);
                    Assert.Equal<PixelRect?>(AccessibleButton, overlay.SelectedBounds);
                }
                else
                {
                    Assert.DoesNotContain(overlay.CandidateSnapshot, candidate => candidate.Bounds == AccessibleButton);
                    Assert.Null(overlay.SelectedBounds);
                    if (outcome == "timeout") Assert.True(providerToken.IsCancellationRequested);
                }
            }
            finally { reply.TrySetResult([]); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ReturningToTheChildBeforeTheNextTimerTickRequiresAFreshClickHit(bool returnBeforeReply) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var replacement = new WindowCandidate(105, new(45, 35, 105, 95), false);
            int calls = 0;
            var overlay = Window(point =>
            {
                Assert.Equal(PointA, point);
                if (Interlocked.Increment(ref calls) > 1) return [replacement];
                entered.TrySetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult();
                return [ChildA, AppA];
            });
            try
            {
                var query = typeof(CaptureOverlayWindow).GetMethod("QueryCandidatesAsync", Private)!
                    .CreateDelegate<Func<PixelPoint, Task>>(overlay);
                var stale = query(PointA);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                Run(overlay, "UpdatePointerPosition", new PixelPoint(180, 140));
                if (!returnBeforeReply)
                {
                    release.TrySetResult();
                    await stale;
                    Assert.Equal(AppA, Assert.Single(overlay.CandidateSnapshot));
                }
                Run(overlay, "UpdatePointerPosition", PointA);
                Run(overlay, "RequestWindowSelection", false);
                release.TrySetResult();
                await G02TestSupport.UntilAsync(() => !Field<bool>(overlay, "queryPending"), token);
                Assert.Equal(2, calls);
                Assert.Equal<PixelRect?>(replacement.Bounds, overlay.SelectedBounds);
            }
            finally { release.TrySetResult(); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task DelayedHoverWithinTheSameChildPreservesTabSelectionUntilTheNextExactHit() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var next = new PixelPoint(PointA.X + 1, PointA.Y);
            var sibling = ChildA with { Handle = (nint)109 };
            var overlay = Window(point =>
            {
                if (point == next) return [sibling, AppA];
                entered.TrySetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult();
                return [ChildA, AppA];
            });
            try
            {
                Run(overlay, "ApplyCandidates", new WindowCandidate[] { ChildA, AppA }, PointA);
                var hwnd = new System.Windows.Interop.WindowInteropHelper(overlay).EnsureHandle();
                var source = System.Windows.Interop.HwndSource.FromHwnd(hwnd)!;
                Run(overlay, "OnPreviewKeyDown", new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Tab)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                Assert.Equal(ChildA, overlay.CandidateSnapshot[overlay.CandidateIndex]);
                var query = typeof(CaptureOverlayWindow).GetMethod("QueryCandidatesAsync", Private)!
                    .CreateDelegate<Func<PixelPoint, Task>>(overlay);
                var stale = query(PointA);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                Run(overlay, "UpdatePointerPosition", next);
                release.TrySetResult();
                await stale;
                Assert.Equal(ChildA, overlay.CandidateSnapshot[overlay.CandidateIndex]);
                Run(overlay, "RequestWindowSelection", false);
                await G02TestSupport.UntilAsync(() => !Field<bool>(overlay, "queryPending"), token);
                Assert.Contains(sibling, overlay.CandidateSnapshot);
                Assert.Equal<PixelRect?>(AppA.Bounds, overlay.SelectedBounds);
            }
            finally { release.TrySetResult(); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task ClickWithoutDragRestoresActionsInManualMode() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            var overlay = Window(_ => []);
            try
            {
                Run(overlay, "CycleDetection");
                Run(overlay, "CycleDetection");
                overlay.CaptureDragPointer = () => true;
                var toolbar = Field<System.Windows.Controls.Border>(overlay, "toolbar");
                Run(overlay, "OnMouseLeftButtonDown", new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    { RoutedEvent = System.Windows.UIElement.MouseLeftButtonDownEvent });
                Assert.Equal(System.Windows.Visibility.Collapsed, toolbar.Visibility);
                Run(overlay, "OnMouseLeftButtonUp", new MouseButtonEventArgs(Mouse.PrimaryDevice, 1, MouseButton.Left)
                    { RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent });
                Assert.Null(overlay.SelectedBounds);
                Assert.Equal(System.Windows.Visibility.Visible, toolbar.Visibility);
            }
            finally { overlay.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task CrossingANativeChildEdgeKeepsOnlyTheRootUntilTheSiblingIsResolved() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var siblingPoint = new PixelPoint(161, 58);
            var sibling = new WindowCandidate(103, new(145, 40, 60, 55), true);
            var overlay = Window(p => p == PointA ? [ChildA, AppA] : [sibling, AppA]);
            try
            {
                var query = typeof(CaptureOverlayWindow).GetMethod("QueryCandidatesAsync", Private)!
                    .CreateDelegate<Func<PixelPoint, Task>>(overlay);
                await query(PointA).WaitAsync(TimeSpan.FromSeconds(2), token);
                Run(overlay, "UpdatePointerPosition", siblingPoint);
                Assert.True(Field<bool>(overlay, "boundaryLookupNeeded"));
                Assert.Equal(AppA, Assert.Single(overlay.CandidateSnapshot));
                await query(siblingPoint).WaitAsync(TimeSpan.FromSeconds(2), token);
                Assert.Equal(new[] { sibling, AppA }, overlay.CandidateSnapshot);
            }
            finally { overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ManualDragOwnsItsBoundsAcrossALateWindowOrFineReply(bool fine, bool releaseDragFirst) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var overlay = Window(_ =>
            {
                entered.TrySetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult();
                return [ChildA, AppA];
            });
            var end = new PixelPoint(156, 130);
            var expected = PixelRect.FromPoints(PointA, end);
            var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = System.Windows.UIElement.MouseLeftButtonDownEvent };
            var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = System.Windows.UIElement.MouseLeftButtonUpEvent };
            try
            {
                int captureAttempts = 0;
                overlay.CaptureDragPointer = () => { captureAttempts++; return true; };
                if (fine)
                {
                    Run(overlay, "ApplyCandidates", new WindowCandidate[] { ChildA, AppA }, PointA);
                    overlay.FineLookup = async (_, _, _) =>
                    {
                        entered.TrySetResult();
                        await release.Task;
                        return [AccessibleButton];
                    };
                    Run(overlay, "RequestFinePick");
                }
                else Run(overlay, "RequestWindowSelection", false);
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                Run(overlay, "OnMouseLeftButtonDown", down);
                Assert.Equal(1, captureAttempts);
                Assert.True(Field<SelectionModel>(overlay, "selection").IsDragging);
                Assert.Null(Field<PixelPoint?>(overlay, "requestPoint"));
                Run(overlay, "UpdatePointerPosition", end);
                Run(overlay, "RefreshPointerAndDrag");
                Assert.Equal<PixelRect?>(expected, overlay.SelectedBounds);
                Assert.DoesNotContain("F3", overlay.PointerHint!);
                if (releaseDragFirst) Run(overlay, "OnMouseLeftButtonUp", up);
                release.TrySetResult();
                await G02TestSupport.UntilAsync(() => !Field<bool>(overlay, "queryPending") &&
                    Field<CancellationTokenSource?>(overlay, "fineLookup") is null, token);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                Assert.Equal<PixelRect?>(expected, overlay.SelectedBounds);
                Assert.Equal(!releaseDragFirst, Field<SelectionModel>(overlay, "selection").IsDragging);
                if (!releaseDragFirst) Run(overlay, "OnMouseLeftButtonUp", up);
                Assert.Null(overlay.PointerHint);
                Assert.Equal<PixelRect?>(expected, overlay.SelectedBounds);
            }
            finally { release.TrySetResult(); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task QuickCopyClickWithoutAWindowKeepsWaitingForARealSelection() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            var bounds = new PixelRect(0, 0, 100, 100);
            var overlay = new CaptureOverlayWindow(bounds, regionOnly: true, locator: new Locator(_ => []), readCursor: () => PointA);
            try
            {
                overlay.BindFrozenFrame(new CaptureFrame(bounds.Origin, 100, 100, 400, new byte[40000]));
                overlay.ConfigureQuickCopy();
                Run(overlay, "ApplyCandidates", Array.Empty<WindowCandidate>(), PointA);
                Run(overlay, "RequestWindowSelection", false);
                Assert.Null(overlay.SelectedBounds);
                Assert.True(Field<bool>(overlay, "copyOnRelease"));
            }
            finally { overlay.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task CrossingOverlappingPopupImmediatelyInvalidatesTheOldBackgroundWindow() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var popup = new WindowCandidate((nint)303, new(115, 40, 55, 80), false);
            var atPopup = new PixelPoint(135, 60);
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var overlay = Window(point =>
            {
                if (point == atPopup) return [popup];
                waiting.TrySetResult();
                release.Task.WaitAsync(TimeSpan.FromSeconds(4), token).GetAwaiter().GetResult();
                return [AppA];
            });
            try
            {
                Run(overlay, "ApplyCandidates", new WindowCandidate[] { AppA }, PointA);
                typeof(CaptureOverlayWindow).GetField("hoveredRoot", Private)!.SetValue(overlay, AppA.Bounds);
                typeof(CaptureOverlayWindow).GetField("windowsAboveRoot", Private)!.SetValue(overlay, new[] { popup.Bounds });
                var query = typeof(CaptureOverlayWindow).GetMethod("QueryCandidatesAsync", Private)!
                    .CreateDelegate<Func<PixelPoint, Task>>(overlay);
                var stale = query(PointA);
                await waiting.Task.WaitAsync(TimeSpan.FromSeconds(2), token);
                Run(overlay, "UpdatePointerPosition", atPopup);
                Assert.True(Field<bool>(overlay, "boundaryLookupNeeded"));
                Assert.Empty(overlay.CandidateSnapshot);
                release.TrySetResult();
                await stale;
                Assert.Empty(overlay.CandidateSnapshot);
                await query(atPopup);
                Assert.Equal(popup, Assert.Single(overlay.CandidateSnapshot));
            }
            finally { release.TrySetResult(); overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task WindowOnlyAndManualModesRespectExplicitClickAndPrecisionKeys() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            int calls = 0;
            var overlay = Window(_ => { calls++; return [ChildA, AppA]; });
            try
            {
                Assert.Equal("窗口与控件 · F3 切换模式", overlay.PointerHint);
                Run(overlay, "CycleDetection");
                Assert.Equal("仅窗口 · F3 切换模式", overlay.PointerHint);
                Run(overlay, "RequestWindowSelection", false);
                await G02TestSupport.UntilAsync(() => !Field<bool>(overlay, "queryPending"), token);
                Assert.Equal<PixelRect?>(AppA.Bounds, overlay.SelectedBounds);
                Run(overlay, "ResetSelection");
                Run(overlay, "CycleDetection");
                Assert.Equal("手动框选 · F3 切换模式", overlay.PointerHint);
                int before = calls;
                Run(overlay, "RequestWindowSelection", false);
                Run(overlay, "RequestFinePick");
                Assert.Equal(before, calls);
                Assert.Null(overlay.SelectedBounds);
                Assert.Empty(overlay.CandidateSnapshot);
            }
            finally { overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public void ExplicitApplicationRulesRoundTripAndCanBeRemoved()
    {
        string directory = Path.Combine(Path.GetTempPath(), "snapfusion-rules-" + Guid.NewGuid().ToString("N"));
        try
        {
            var rules = new WindowDetectionRules(directory);
            Assert.False(rules.HasRules);
            rules.Remember("example.exe", WindowDetection.Manual);
            var reloaded = new WindowDetectionRules(directory);
            Assert.Equal(WindowDetection.Manual, reloaded.For("EXAMPLE.exe"));
            Assert.Equal(WindowDetection.Controls, reloaded.For("other.exe"));
            reloaded.Remember("example.exe", WindowDetection.Controls);
            Assert.False(new WindowDetectionRules(directory).HasRules);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public Task WheelUsesOnlyContainingCandidatesAndStopsAtEachEnd() =>
        G02TestSupport.RunOnStaDispatcherAsync((_, _) =>
        {
            int calls = 0;
            var overlay = Window(_ => { calls++; return []; });
            try
            {
                var fine = ChildA with { Bounds = AccessibleButton };
                Run(overlay, "ApplyCandidates", new[] { fine, ChildA, AppA }, PointA);
                Assert.True(overlay.StepCandidateByWheel(-60));
                Assert.Equal(2, overlay.CandidateIndex);
                Assert.True(overlay.StepCandidateByWheel(-60));
                Assert.Equal(1, overlay.CandidateIndex);
                overlay.StepCandidateByWheel(-240);
                Assert.Equal(0, overlay.CandidateIndex);
                Run(overlay, "ApplyCandidates", new[] { fine, ChildA, AppA }, PointA);
                Assert.Equal(0, overlay.CandidateIndex);
                overlay.StepCandidateByWheel(120);
                Assert.Equal(1, overlay.CandidateIndex);
                Assert.Equal(0, calls);
                Run(overlay, "RequestWindowSelection", false);
                Assert.Equal(ChildA.Bounds, overlay.SelectedBounds);
                Assert.False(overlay.StepCandidateByWheel(-120));
            }
            finally { overlay.Close(); }
            return Task.CompletedTask;
        }, TestContext.Current.CancellationToken, null);

    [Fact]
    public Task WheelRequestsAccessibleControlsOnceWhenNativeWindowHasNoChildren() =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token, _) =>
        {
            var overlay = Window(_ => [AppA]);
            int calls = 0;
            overlay.FineLookup = (_, _, _) => { calls++; return Task.FromResult<IReadOnlyList<PixelRect>>([AccessibleButton]); };
            try
            {
                Run(overlay, "ApplyCandidates", new[] { AppA }, PointA);
                Assert.True(overlay.StepCandidateByWheel(-120));
                await G02TestSupport.UntilAsync(() => overlay.CandidateSnapshot.Count == 2, token);
                Assert.Equal(AccessibleButton, overlay.CandidateSnapshot[overlay.CandidateIndex].Bounds);
                overlay.StepCandidateByWheel(120);
                Assert.Equal(AppA, overlay.CandidateSnapshot[overlay.CandidateIndex]);
                overlay.StepCandidateByWheel(-120);
                Assert.Equal(1, calls);
            }
            finally { overlay.Close(); }
        }, TestContext.Current.CancellationToken, null);

    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public Task RequestedPixelsRunOffTheUiThreadAndReuseTheFrozenFrame(bool direct,bool withNative) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token,_) =>
        {
            var window=Window(_=>withNative?[AppA]:[]);
            int ui=Environment.CurrentManagedThreadId, calls=0, native=0, worker=0;
            window.FineLookup=(_,_,_)=>{native++;return Task.FromResult<IReadOnlyList<PixelRect>>([]);};
            window.PixelLookup=(f,box,p,ct,text)=>
            {
                worker=Environment.CurrentManagedThreadId;
                if (ReferenceEquals(f,Field<CaptureFrame>(window,"frozenFrame")) && text==direct &&
                    box==(withNative?AppA.Bounds:f.Bounds) && p==PointA && !ct.IsCancellationRequested) calls++;
                return [AccessibleButton];
            };
            try
            {
                Run(window,"ApplyCandidates",withNative?new[]{AppA}:Array.Empty<WindowCandidate>(),PointA);
                Assert.Equal(0,calls);
                if (direct) window.RequestControl(true);
                else Assert.True(window.StepCandidateByWheel(-120));
                await G02TestSupport.UntilAsync(()=> Field<CancellationTokenSource?>(window,"fineLookup") is null,token);
                Assert.Equal(1,calls); Assert.NotEqual(ui,worker); Assert.Equal(direct?0:1,native);
                Assert.Equal(AccessibleButton,window.CandidateSnapshot[window.CandidateIndex].Bounds);
                Run(window,"RequestWindowSelection",false);
                Assert.Equal<PixelRect?>(AccessibleButton,window.SelectedBounds);
            }
            finally { window.Close(); }
        }, TestContext.Current.CancellationToken,null);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task PixelRepliesCannotReplaceManualDragOrFollowAPointerRoundTrip(bool drag) =>
        G02TestSupport.RunOnStaDispatcherAsync(async (token,_) =>
        {
            var window=Window(_=>[AppA]);
            var entered=new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var gate=new ManualResetEventSlim();
            window.PixelLookup=(_,_,_,ct,_)=>{entered.TrySetResult(ct);gate.Wait(TimeSpan.FromSeconds(2),token);return [AccessibleButton];};
            try
            {
                Run(window,"ApplyCandidates",new[]{AppA},PointA);
                window.RequestControl(true);
                var ct=await entered.Task.WaitAsync(TimeSpan.FromSeconds(2),token);
                if(drag)
                {
                    window.CaptureDragPointer=()=>true;
                    Run(window,"OnMouseLeftButtonDown",new MouseButtonEventArgs(Mouse.PrimaryDevice,1,MouseButton.Left)
                        { RoutedEvent=System.Windows.UIElement.MouseLeftButtonDownEvent });
                }
                else
                {
                    Run(window,"UpdatePointerPosition",new PixelPoint(71,60));
                    Run(window,"UpdatePointerPosition",PointA);
                }
                Assert.True(ct.IsCancellationRequested);
                gate.Set();
                await Task.Delay(50,token);
                Assert.DoesNotContain(window.CandidateSnapshot,c=>c.Bounds==AccessibleButton);
            }
            finally { gate.Set(); window.Close(); }
        }, TestContext.Current.CancellationToken,null);

    [Fact]
    public void SnapUsesPhysicalExclusiveEdgesOnlyInsideTheHalo()
    {
        PixelRect r=new(-160,20,90,36);
        Assert.Equal(new PixelPoint(-160,56),CaptureOverlayWindow.SnapPoint(r,new(-158,54),4));
        Assert.Equal(new PixelPoint(-70,30),CaptureOverlayWindow.SnapPoint(r,new(-73,30),4));
        Assert.Equal(new PixelPoint(-72,114),CaptureOverlayWindow.SnapPoint(r,new(-72,114),4));
    }

    private static CaptureOverlayWindow Window(Func<PixelPoint, IReadOnlyList<WindowCandidate>> find) =>
        new(new CaptureFrame(new(0, 0), 320, 240, 320 * 4, new byte[320 * 240 * 4]), new Locator(find), () => PointA);

    private static T Field<T>(CaptureOverlayWindow window, string name) =>
        (T)typeof(CaptureOverlayWindow).GetField(name, Private)!.GetValue(window)!;
    private static void Run(CaptureOverlayWindow window, string method, params object[] parameters) =>
        typeof(CaptureOverlayWindow).GetMethod(method, Private)!.Invoke(window, parameters);
    private sealed class Locator(Func<PixelPoint, IReadOnlyList<WindowCandidate>> find) : IWindowLocator
    {
        public IReadOnlyList<WindowCandidate> FindCandidates(PixelPoint point, bool includeInvisibleBorders = false) => find(point);
    }
}
