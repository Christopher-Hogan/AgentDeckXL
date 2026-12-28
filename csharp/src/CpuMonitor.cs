sealed record CpuReading(int Utility = -1, int Busy = -1)
{
    public int Display => Utility >= 0 ? Math.Min(100, Utility) : Busy;

    static string Percent(int value) => value < 0 ? "unavailable" : $"{value}%";
    public string Description => $"CPU utility (frequency-adjusted) {Percent(Utility)}. CPU busy time {Percent(Busy)}. " +
        (Utility >= 0 ? "The key shows utility capped at 100%." :
         Busy >= 0 ? "The key is using busy time as a fallback." : "Waiting for CPU samples.");
}

sealed class CpuMonitor : IDisposable
{
    PerformanceCounter? counter;
    long retryAt;
    (long Idle, long Total)? previous;

    public CpuReading Read()
    {
        var times = SysInfo.CpuTimes();
        var reading = Measure(previous, times, ReadUtility());
        previous = times;
        return reading;
    }

    static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    internal static CpuReading Measure((long Idle, long Total)? before, (long Idle, long Total)? after, float utility)
    {
        int busy = -1;
        if (before is { } first && after is { } last)
        {
            long total = last.Total - first.Total, idle = last.Idle - first.Idle;
            if (total > 0 && idle >= 0 && idle <= total)
                busy = Round(100.0 * (total - idle) / total);
        }
        return new(float.IsFinite(utility) && utility >= 0 ? Round(utility) : -1, busy);
    }

    float ReadUtility()
    {
        if (Environment.TickCount64 < retryAt) return -1;
        try
        {
            if (counter == null)
            {
                counter = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
                counter.NextValue(); // The first sample only establishes a baseline.
                return -1;
            }
            return counter.NextValue();
        }
        catch (Exception ex) when (ex is InvalidOperationException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException)
        {
            counter?.Dispose();
            counter = null;
            retryAt = Environment.TickCount64 + 60000;
            AppLog.Write("CPU utility unavailable, using busy time. " + ex.Message);
            return -1;
        }
    }

    public void Dispose() => counter?.Dispose();
}
