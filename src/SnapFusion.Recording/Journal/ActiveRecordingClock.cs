namespace SnapFusion.Recording.Journal;

/// <summary>Monotonic elapsed recording time; paused wall time is excluded.</summary>
public sealed class ActiveRecordingClock(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider timeProvider = timeProvider ?? TimeProvider.System;
    private readonly object gate = new();
    private long accumulated;
    private long runningSince;
    private bool running;
    public bool IsRunning { get { lock (gate) return running; } }
    public long Ticks
    {
        get
        {
            lock (gate)
            {
                long elapsed = checked(accumulated + (running ? Elapsed() : 0));
                return checked((long)(elapsed * (decimal)TimeSpan.TicksPerSecond / timeProvider.TimestampFrequency));
            }
        }
    }
    public void Resume()
    {
        lock (gate)
        {
            if (running) throw new InvalidOperationException("RECORDING_ALREADY_RUNNING");
            if (timeProvider.TimestampFrequency <= 0) throw new InvalidOperationException("INVALID_CLOCK");
            runningSince = timeProvider.GetTimestamp(); running = true;
        }
    }
    public void Pause()
    {
        lock (gate)
        {
            if (!running) throw new InvalidOperationException("RECORDING_ALREADY_PAUSED");
            accumulated = checked(accumulated + Elapsed()); running = false;
        }
    }
    private long Elapsed()
    {
        long value = checked(timeProvider.GetTimestamp() - runningSince);
        return value >= 0 ? value : throw new InvalidOperationException("NON_MONOTONIC_CLOCK");
    }
}
