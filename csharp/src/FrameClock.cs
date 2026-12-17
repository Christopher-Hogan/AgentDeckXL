using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

// One process-local high-resolution deadline per active frame. Never queue a backlog.
sealed class FrameClock : WaitHandle
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, string? name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint callback, nint context, bool resume);

    public FrameClock() => SafeWaitHandle = CreateWaitableTimerExW(0, null, 2, 0x100002);
    long next;
    public async Task Pace(long start, int fps, CancellationToken token)
    {
        if (fps <= 0)
        {
            next = 0;
            await Task.Delay(35, token);
            return;
        }
        long period = Stopwatch.Frequency / fps;
        if (next == 0 || start - next > period) next = start;
        next += period;
        long now = Stopwatch.GetTimestamp();
        if (next <= now) { next = now; await Task.Yield(); return; }
        var delay = Stopwatch.GetElapsedTime(now, next);
        long relative = -Math.Max(1, delay.Ticks);
        if (SafeWaitHandle.IsInvalid || !SetWaitableTimer(SafeWaitHandle, ref relative, 0, 0, 0, false))
        {
            await Task.Delay(delay, token);
            return;
        }
        var elapsed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var registration = ThreadPool.RegisterWaitForSingleObject(this,
            static (state, _) => ((TaskCompletionSource)state!).TrySetResult(), elapsed, delay + TimeSpan.FromMilliseconds(50), true);
        try { await elapsed.Task.WaitAsync(token); }
        finally { registration.Unregister(null); }
    }
}
