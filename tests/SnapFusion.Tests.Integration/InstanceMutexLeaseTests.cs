using System.Runtime.ExceptionServices;
using SnapFusion.App.Services;

namespace SnapFusion.Tests.Integration;

public sealed class InstanceMutexLeaseTests
{
    [Fact]
    public void LiveOwnerRejectsASecondThreadWithoutChangingOwnership()
    {
        string name = Name();
        using var primary = InstanceMutexLease.TryAcquire(name);
        Assert.NotNull(primary);
        OnOtherThread(() =>
        {
            using var secondary = InstanceMutexLease.TryAcquire(name);
            Assert.Null(secondary);
        });
        using var observer = Mutex.OpenExisting(name);
        OnOtherThread(() => Assert.False(observer.WaitOne(0)));
    }

    [Fact]
    public void ExistingUnownedObjectDoesNotPreventANewPrimary()
    {
        string name = Name();
        using var retained = new Mutex(false, name, out bool created);
        Assert.True(created);
        OnOtherThread(() =>
        {
            using var primary = InstanceMutexLease.TryAcquire(name);
            Assert.NotNull(primary);
        });
        Assert.True(retained.WaitOne(0));
        retained.ReleaseMutex();
    }

    [Fact]
    public void AbandonedOwnerCanBeReplacedWhileAnotherHandleKeepsTheObjectAlive()
    {
        string name = Name();
        using var retained = new Mutex(false, name);
        OnOtherThread(() =>
        {
            using var abandonedOwner = Mutex.OpenExisting(name);
            Assert.True(abandonedOwner.WaitOne(0));
            // Deliberately end this owned thread without ReleaseMutex, like an abrupt process exit.
            // The retained handle ensures the kernel object survives its original owner.
        });
        using var replacement = InstanceMutexLease.TryAcquire(name);
        Assert.NotNull(replacement);
        OnOtherThread(() =>
        {
            using var secondary = InstanceMutexLease.TryAcquire(name);
            Assert.Null(secondary);
        });
    }

    [Fact]
    public void NormalDisposeReleasesOwnershipBeforeTheOwningThreadTerminates()
    {
        string name = Name();
        using var primary = InstanceMutexLease.TryAcquire(name);
        Assert.NotNull(primary);
        using var retained = Mutex.OpenExisting(name);
        primary.Dispose();
        primary.Dispose();
        OnOtherThread(() =>
        {
            // Unlike an abandoned owner, normal shutdown must acquire without throwing.
            Assert.True(retained.WaitOne(0));
            retained.ReleaseMutex();
        });
    }

    private static string Name() => "Local\\SnapFusion.Instance.Test." + Guid.NewGuid().ToString("N");

    private static void OnOtherThread(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)), "Owned mutex test thread did not terminate.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
