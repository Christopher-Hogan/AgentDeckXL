using System.Runtime.InteropServices;

// Use a monotonic clock so a clock correction cannot turn a stalled device into a reset loop.
sealed class RecoveryPolicy
{
    const long Minute = 60_000;
    readonly Queue<long> faults = new();
    readonly Queue<long> attempts = new();

    public bool RecordFault(long now, bool matched, bool writeFailure)
    {
        if (!matched || !writeFailure) return false;
        while (faults.TryPeek(out var t) && now - t > 90_000) faults.Dequeue();
        faults.Enqueue(now);
        if (faults.Count < 3) return false;
        faults.Dequeue();
        return true;
    }

    public bool ReserveRestart(long now, string serial, bool present, bool manual = false)
    {
        if (!present || serial != RecoveryTarget.Serial) return false;
        while (attempts.TryPeek(out var t) && now - t >= 60 * Minute) attempts.Dequeue();
        if (attempts.Count != 0 && now - attempts.Last() < (manual ? 30_000 : 5 * Minute)) return false;
        if (!manual && attempts.Count >= 2) return false;
        attempts.Enqueue(now);
        faults.Clear();
        return true;
    }
}

static class Recovery
{
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Locate_DevNodeW(out uint node, string deviceId, uint flags);

    public static bool Present(string serial) => serial == RecoveryTarget.Serial &&
        CM_Locate_DevNodeW(out _, RecoveryTarget.DeviceId, 0) == 0;

    // The normal process never runs elevated or creates a task. Only the installed
    // triggerless task with this exact executable, argument list and device is used.
    public static async Task Restart(string serial, CancellationToken stop)
    {
        if (!Present(serial)) throw new InvalidOperationException("Configured XL is absent.");
        await Task.Run(() => RunTask(serial, stop), stop).WaitAsync(TimeSpan.FromSeconds(65), stop);
    }

    static void RunTask(string serial, CancellationToken stop)
    {
        dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", true)!)!;
        service.Connect();
        dynamic root = service.GetFolder(@"\");
        dynamic task = root.GetTask(RecoveryTarget.TaskName);
        dynamic def = task.Definition;
        if (!task.Enabled || def.Actions.Count != 1 || def.Triggers.Count != 0)
            throw new InvalidOperationException("Check the XL recovery task definition.");
        dynamic action = def.Actions.Item(1);
        if (action.Type != 0 ||
            !string.Equals((string)action.Path, RecoveryTarget.Utility, StringComparison.OrdinalIgnoreCase) ||
            (string)action.Arguments != RecoveryTarget.Arguments ||
            !string.Equals((string)action.WorkingDirectory, Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Unexpected XL recovery action.");
        stop.ThrowIfCancellationRequested();
        if (!Present(serial)) throw new IOException("XL disconnected before restart.");
        DateTime previous = task.LastRunTime;
        task.Run(null);
        var timer = Stopwatch.StartNew();
        while (timer.Elapsed < TimeSpan.FromSeconds(62))
        {
            if (stop.WaitHandle.WaitOne(350)) stop.ThrowIfCancellationRequested();
            task = root.GetTask(RecoveryTarget.TaskName);
            if ((int)task.State != 3 || (DateTime)task.LastRunTime == previous) continue;
            int result = task.LastTaskResult;
            if (result == 0) return;
            throw new IOException($"Windows XL restart returned 0x{result:X8}.");
        }
        throw new TimeoutException("Windows did not confirm the XL restart.");
    }
}
