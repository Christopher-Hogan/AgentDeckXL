using System.Runtime.InteropServices;

static class Calendar
{
    static readonly object gate = new();
    static Task<Meeting[]>? pending;
    static DateTime stamp;

    public static async Task<Meeting[]> Read()
    {
        Task<Meeting[]> job;
        lock (gate)
        {
            if (pending == null || (pending.IsCompleted && DateTime.UtcNow - stamp > TimeSpan.FromSeconds(10)))
            {
                stamp = DateTime.UtcNow;
                var result = new TaskCompletionSource<Meeting[]>(TaskCreationOptions.RunContinuationsAsynchronously);
                var thread = new Thread(() =>
                {
                    try { result.SetResult(Outlook()); }
                    catch (Exception ex) { result.SetException(ex); }
                })
                { IsBackground = true, Name = "Outlook calendar" };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();
                pending = result.Task;
            }
            job = pending;
        }
        return await job.WaitAsync(TimeSpan.FromSeconds(45));
    }
    static Meeting[] Outlook()
    {
        var objects = new Stack<object>();
        dynamic Track(object item) { objects.Push(item); return item; }
        var meetings = new List<Meeting>();
        try
        {
            var type = Type.GetTypeFromProgID("Outlook.Application") ?? throw new InvalidOperationException("Classic Outlook is unavailable.");
            dynamic app = Track(Activator.CreateInstance(type)!);
            dynamic session = Track(app.GetNamespace("MAPI"));
            dynamic folder = Track(session.GetDefaultFolder(9));
            dynamic items = Track(folder.Items);
            items.Sort("[Start]"); items.IncludeRecurrences = true;
            var now = DateTime.Now;
            dynamic filtered = Track(items.Restrict($"[Start] <= '{now.AddHours(20):g}' AND [End] >= '{now:g}'"));
            dynamic? item = filtered.GetFirst();
            while (item != null)
            {
                try
                {
                    if (!(bool)item.AllDayEvent && (int)item.MeetingStatus is not (5 or 7))
                    {
                        string body = (string?)item.Body ?? "";
                        var link = Regex.Match(body, @"https://teams\.(microsoft|live)\.com/(l/meetup-join|meet)/[^\s<>""]+", RegexOptions.IgnoreCase).Value;
                        meetings.Add(new Meeting((string?)item.Subject ?? "", (DateTime)item.Start, (DateTime)item.End, link, (string?)item.RequiredAttendees ?? ""));
                    }
                }
                finally { Marshal.ReleaseComObject(item); }
                item = filtered.GetNext();
            }
            return meetings.ToArray();
        }
        finally { foreach (var obj in objects) Marshal.ReleaseComObject(obj); }
    }
    public static Meeting? Nearest(Meeting[] list, bool join)
    {
        var now = DateTime.Now;
        return list.Where(m => m.End >= now && m.Start <= now.AddMinutes(20) && (!join || m.Link != ""))
            .MinBy(m => Math.Abs((m.Start - now).TotalMinutes));
    }
}

sealed class Telemetry(Dashboard dashboard)
{
    readonly string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
    readonly UsageScanner scanner = new();
    readonly CodexMonitor codex = new(Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"), "sessions"), AppLog.Folder);
    readonly Dictionary<string, Known> known = [];
    sealed class Known
    {
        public string State = "", Path = "";
        public DateTime Flash, Stamp, Tried;
        public TailInfo Tail = new();
    }
    PerformanceCounter[]? zones;
    int Temperature()
    {
        if (zones == null)
        {
            const string category = "Thermal Zone Information";
            var all = new PerformanceCounterCategory(category).GetInstanceNames();
            var cpu = all.Where(z => z.Contains("CPU", StringComparison.OrdinalIgnoreCase)).ToArray();
            zones = (cpu.Length == 0 ? all : cpu).Select(z => new PerformanceCounter(category, "High Precision Temperature", z, true)).ToArray();
        }
        double value = zones.Select(z => z.NextValue()).DefaultIfEmpty().Max();
        return value > 0 ? (int)Math.Round(value / 10 - 273.15) : -1;
    }
    public void Start(CancellationToken token)
    {
        void Poll(string name, int seconds, Func<Task> action)
        {
            _ = Task.Run(async () =>
            {
                string last = "";
                while (!token.IsCancellationRequested)
                {
                    try { await action(); last = ""; }
                    catch (Exception ex) { if (ex.Message != last) AppLog.Write(name + ": " + ex.Message); last = ex.Message; }
                    await Task.Delay(seconds * 1000, token);
                }
            }, token);
        }
        Poll("sessions", 1, () => { Sessions(); return Task.CompletedTask; });
        Poll("Codex", 1, () => { CodexData(); return Task.CompletedTask; });
        Poll("usage", 15, () => { UsageTotals(); return Task.CompletedTask; });
        Poll("mic", 1, () => { dashboard.MicStatus = Mic.State(); return Task.CompletedTask; });
        Poll("32-inch input", 10, () => WindowsTools.RefreshInput32(dashboard));
        _ = Task.Run(async () =>
        {
            using var cpu = new CpuMonitor();
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do { dashboard.Cpu = cpu.Read(); } while (await timer.WaitForNextTickAsync(token));
        }, token);
        Poll("system", 2, () => { SystemStats(); return Task.CompletedTask; });
        Poll("temperature", TemperatureMonitor.IntervalSeconds, () => { Temperatures(); return Task.CompletedTask; });
        Poll("Outlook", 60, CalendarUpdate);
        if (dashboard.Fps > 0) Spectrum.Start();
    }
    public void SystemStats()
    {
        dashboard.Ram = SysInfo.MemoryPercent();
        using var process = Process.GetProcessesByName("PresentationSettings").FirstOrDefault();
        dashboard.Presenting = process != null;
    }
    public void Temperatures()
    {
        int gpu = SysInfo.GpuTemp(), cpu = -1;
        try { cpu = Temperature(); }
        finally { dashboard.Temperatures.Update(cpu, gpu, Environment.TickCount64); }
    }
    public async Task CalendarUpdate()
    {
        var meetings = await Calendar.Read();
        var now = DateTime.Now;
        dashboard.Next = meetings.Where(m => m.Start > now.AddMinutes(-10)).MinBy(m => m.Start) ?? meetings.MaxBy(m => m.Start);
    }
    public void UsageTotals()
    {
        scanner.Scan(Path.Combine(root, "projects"));
        dashboard.Today = new(scanner.In + scanner.CacheRead + scanner.CacheWrite, scanner.Out, scanner.CacheRead, scanner.Requests, scanner.HourOut);
    }
    public void CodexData()
    {
        codex.Scan(DateTime.Now);
        dashboard.CodexSessions = codex.Sessions;
        dashboard.CodexToday = codex.Today;
    }
    public void Sessions()
    {
        string directory = Path.Combine(root, "sessions"), projects = Path.Combine(root, "projects");
        var active = new List<Session>();
        var seen = new HashSet<string>();
        var now = DateTime.Now;
        if (Directory.Exists(directory)) foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(stream);
                string Get(string key) => doc.RootElement.TryGetProperty(key, out var v) ? v.ToString() : "";
                DateTime Time(string key) => long.TryParse(Get(key), out var ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms).LocalDateTime : now;
                if (!int.TryParse(Get("pid"), out int pid)) continue;
                using var process = Process.GetProcessById(pid);
                if (process.HasExited) continue;
                string id = Get("sessionId"), key = pid + "|" + id;
                seen.Add(key);
                if (!known.TryGetValue(key, out var k)) known[key] = k = new();
                var state = Get("status") switch { "" or "idle" => "ready", var status => status };
                if (k.State == "busy" && state != "busy") k.Flash = now.AddSeconds(20);
                k.State = state;
                if (k.Path == "" && now - k.Tried > TimeSpan.FromSeconds(10) && Directory.Exists(projects) && Regex.IsMatch(id, @"^[\w-]+$"))
                {
                    k.Tried = now;
                    k.Path = Directory.EnumerateFiles(projects, id + ".jsonl", SearchOption.AllDirectories).FirstOrDefault() ?? "";
                }
                if (k.Path != "" && File.GetLastWriteTimeUtc(k.Path) is var stamp && stamp != k.Stamp)
                {
                    k.Tail = UsageScanner.ReadTail(k.Path, 600000); k.Stamp = stamp;
                }
                var title = Get("nameSource") == "user" && Get("name") != "" ? Get("name") : Path.GetFileName(Path.TrimEndingDirectorySeparator(Get("cwd")));
                var session = new Session(pid, title, state, Time("statusUpdatedAt"), Time("startedAt"), k.Flash, k.Tail);
                active.Add(PromptDetection.Claude(session, AppLog.Folder, Guid.TryParse(id, out var guid) ? guid : Guid.Empty, k.Stamp));
            }
            catch (Exception e) when (e is IOException or JsonException or ArgumentException or InvalidOperationException or UnauthorizedAccessException) { }
        }
        foreach (var stale in known.Keys.Except(seen).ToList()) known.Remove(stale);
        dashboard.Sessions = active.OrderBy(s => s.State == "busy").ThenBy(s => s.Started).ToArray();
    }
}
