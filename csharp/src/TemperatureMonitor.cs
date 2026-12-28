enum HeatLevel { Unknown, Green, Yellow, Red }

sealed class TemperatureMonitor
{
    public const int IntervalSeconds = 5;
    const int HoldSeconds = 30;
    readonly Channel cpu = new(85, 95, 100), gpu = new(80, 85, 87);
    readonly Tile template;
    public volatile Tile Current;

    public TemperatureMonitor()
    {
        template = new("temp", "CPU / GPU temperature",
            $"Windows thermal zone and NVIDIA GPU, sampled every {IntervalSeconds} seconds. Bars span 30 to 100°C. " +
            $"CPU {cpu.Description} GPU {gpu.Description}",
            new("run", File: Path.Combine(Environment.SystemDirectory, "Taskmgr.exe")), A: -1, B: -1);
        Current = template;
    }

    // Publish values and colors together. Drawing a frame or opening the editor never advances the timers.
    public void Update(int cpuTemp, int gpuTemp, long nowMs)
    {
        Current = template with
        {
            A = cpuTemp, B = gpuTemp,
            C = (int)cpu.Sample(cpuTemp, nowMs), D = (int)gpu.Sample(gpuTemp, nowMs)
        };
    }

    sealed class Channel(int yellow, int sustained, int immediate)
    {
        long? hotSince;
        long lastSample;

        public string Description => $"turns yellow at {yellow}°C and red after {HoldSeconds} seconds at or above " +
            $"{sustained}°C, or immediately at {immediate}°C.";

        public HeatLevel Sample(int value, long nowMs)
        {
            // A missed reading or sleep gap breaks the evidence of continuous heat.
            if (value < sustained || nowMs - lastSample > 2 * IntervalSeconds * 1000)
                hotSince = null;
            lastSample = nowMs;
            if (value < 0) return HeatLevel.Unknown;
            if (value < yellow) return HeatLevel.Green;
            if (value < sustained) return HeatLevel.Yellow;
            hotSince ??= nowMs;
            return value >= immediate || nowMs - hotSince.Value >= HoldSeconds * 1000
                ? HeatLevel.Red : HeatLevel.Yellow;
        }
    }
}
