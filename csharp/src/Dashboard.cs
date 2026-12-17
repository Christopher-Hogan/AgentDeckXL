record Subagent(string Name, string Assignment);
enum PromptKind { None, Question, Approval, Input }
record Session(int Pid, string Project, string State, DateTime Since, DateTime Started, DateTime Flash, TailInfo Tail,
    Guid CodexId = default, long Window = 0, Subagent? Agent = null, PromptKind Prompt = PromptKind.None)
{
    public Session Waiting(PromptKind kind, DateTime at) => kind == PromptKind.None ? this :
        this with { State = "waiting", Since = at, Flash = at.AddSeconds(20), Prompt = kind };
}
record Usage(long Input, long Output, long Cached, int Calls, long[] Hours)
{
    public static Usage Empty = new(0, 0, 0, 0, new long[24]);
    public static Usage Combine(Usage a, Usage b) => new(a.Input + b.Input, a.Output + b.Output, a.Cached + b.Cached,
        a.Calls + b.Calls, a.Hours.Zip(b.Hours, (x, y) => x + y).ToArray());
}
record Meeting(string Subject, DateTime Start, DateTime End, string Link, string Attendees);

sealed class Dashboard(Layout layout, string url, int fps)
{
    public volatile Session[] Sessions = [];
    public volatile int Input32;
    Tile Monitor32()
    {
        int code = Input32;
        string source = code switch { 15 => "DisplayPort", 25 => "Thunderbolt", -1 => "Switching…", _ => "Unknown" };
        return new("input32", "32\" Input", $"Current input: {source}", new("cmd", "monitor-32-input"), A: code);
    }
    public volatile Usage Today = Usage.Empty;
    public volatile Session[] CodexSessions = [];
    public volatile Usage CodexToday = Usage.Empty;
    int scope;
    public void CycleUsage() => Interlocked.Increment(ref scope);
    public const string ClaudeColor = "#FF9B66", CodexColor = "#62CAFF", AgentColor = "#CAA7FF";
    public volatile Meeting? Next;
    public volatile int MicStatus = -1, Cpu, Ram, CpuTemp = -1, GpuTemp = -1;
    public volatile bool Presenting, Connected;
    public volatile string DeviceStatus = "Looking for the XL";
    public readonly int Fps = fps;

    static string Tokens(long n) => n switch
    {
        >= 1000000 when n >= 10000000 || n % 1000000 == 0 => $"{n / 1e6:0}M",
        >= 1000000 => $"{n / 1e6:0.00}M",
        >= 10000 => $"{n / 1e3:0}K",
        >= 1000 => $"{n / 1e3:0.0}K",
        _ => n.ToString()
    };
    static string Elapsed(TimeSpan s) => s.TotalMinutes < 1 ? "<1m" : s.TotalHours < 1 ? $"{s.Minutes}m" : $"{(int)s.TotalHours}h{s.Minutes:00}m";
    static string Model(string model)
    {
        if (model.StartsWith("gpt-", StringComparison.OrdinalIgnoreCase))
            return "GPT-" + model[4..].Split('-')[0];
        var parts = Regex.Replace(model, @"^claude-|\[.*$", "").Split('-', StringSplitOptions.RemoveEmptyEntries);
        var words = parts.Where(p => !p.All(char.IsDigit)).Select(p => char.ToUpperInvariant(p[0]) + p[1..]);
        var numbers = parts.Where(p => p.All(char.IsDigit) && p.Length < 6);
        return (string.Join(' ', words) + " " + string.Join('.', numbers)).Trim();
    }
    public Tile[] Page(string name, Pages? snapshot = null, bool preview = false)
    {
        var page = Enumerable.Repeat(Tile.Empty, 32).ToArray();
        if (name != "live")
        {
            if ((snapshot ?? layout.Snapshot).TryGetValue(name, out var defs))
                for (int i = 0; i < 32; i++) if (defs.TryGetValue(Layout.Pos(i), out var d))
                    page[i] = d.Kind == "mic" ? Tile.MicTile(MicStatus) :
                        d.Do is { T: "cmd", Name: "monitor-32-input" } ? Monitor32() : Tile.Button(d);
            return page;
        }
        var now = DateTime.Now;
        var claude = Sessions;
        var codex = CodexSessions;
        var sessions = claude.Concat(codex).OrderByDescending(s => s.State == "waiting")
            .ThenByDescending(s => s.State == "busy" || s.Flash > now)
            .ThenBy(s => s.Started).ToArray();
        int shown = Math.Min(16, sessions.Length);
        for (int i = 0; i < shown; i++)
        {
            var s = sessions[i];
            var t = s.Tail;
            bool isCodex = s.CodexId != Guid.Empty;
            string provider = s.Agent != null ? "Subagent" : isCodex ? "Codex" : "Claude";
            string color = s.Agent != null ? AgentColor : isCodex ? CodexColor : ClaudeColor;
            string identity = s.Agent == null ? provider : $"Codex subagent {s.Agent.Name} · Project {s.Project}" +
                (s.Agent.Assignment.Length > 0 ? $" · Task {s.Agent.Assignment}" : "");
            long window = isCodex ? s.Window : t.Context > 200000 || Regex.IsMatch(t.Model, "fable|mythos", RegexOptions.IgnoreCase) ? 1000000 : 200000;
            int percent = window > 0 ? (int)Math.Round(100.0 * t.Context / window) : -1;
            var focus = isCodex ? new Command("codex", Url: $"codex://threads/{s.CodexId:D}") : new Command("focus", ProcId: s.Pid);
            bool busy = s.State == "busy";
            string reason = s.Prompt switch { PromptKind.Approval => "Approval", PromptKind.Question => "Question", _ => "Input" };
            string status = s.State == "waiting" ? "Waiting for " + reason.ToLowerInvariant() : s.State;
            page[i] = new("sess", s.Agent?.Name ?? s.Project, $"{identity} · {status}. {t.Model} " +
                (window > 0 ? $"Context usage is {t.Context:N0} of {window:N0} tokens." : "Context size unavailable."),
                focus, s.State, Elapsed(now - s.Since), Color: color, Icon: provider, A: percent, Blink: !busy && s.Flash > now && now.Millisecond < 500,
                ParentProject: s.Agent == null ? "" : s.Project);
            if (shown <= 8) page[8 + i] = new("act", busy ? "Running tool" : "Status", $"{identity}. Current tool or status, with the model underneath.", focus,
                busy ? (t.Tool == "" ? "Thinking" : Regex.Replace(t.Tool, "^mcp__.*__", "")) : s.State switch
                {
                    "stopped" => "Stopped", "waiting" => reason, _ => "Your turn"
                },
                Model(t.Model), busy ? "#FFFFFF" : s.State == "ready" ? "#22C55E" : "#FF7185", Icon: provider);
        }
        if (shown == 0) page[0] = new("act", "Agents", "No active Claude Code or recent Codex sessions.", Value: "No sessions", Color: "#9CA3AF");
        if (Fps > 0) SpectrumTiles(page, shown, preview);
        var a = Today;
        var b = CodexToday;
        var (u, label, tint) = (Volatile.Read(ref scope) % 3) switch
        {
            1 => (a, "Claude", ClaudeColor),
            2 => (b, "Codex", CodexColor),
            _ => (Usage.Combine(a, b), "Both", "#FFFFFF")
        };
        page[16] = new("stat", "OUTPUT", $"Today's output tokens. Claude {a.Output:N0} · Codex {b.Output:N0}. Press to change the usage view.",
            new("usage"), Value: Tokens(u.Output), Sub: label, Color: tint);
        page[17] = new("stat", "CALLS", $"Today's local request counts. Claude {a.Calls:N0} · Codex {b.Calls:N0} usage updates.", Value: u.Calls.ToString(), Sub: "today", Color: tint);
        page[18] = new("stat", "CACHE", $"{label} · Percentage of today's input served from cache.", Value: $"{(u.Input == 0 ? 0 : Math.Round(100.0 * u.Cached / u.Input))}%", Sub: "of " + Tokens(u.Input), Color: "#22C55E");
        string[] labels = ["12a-6a", "6a-12p", "12p-6p", "6p-12a"];
        var max = u.Hours.Max();
        for (int i = 0; i < 4; i++) page[19 + i] = new("chart", labels[i], $"{label} · Hourly output tokens. The pale bar marks the current hour.",
            Color: tint, Sub: label == "Both" ? string.Join(',', b.Hours.Skip(i * 6).Take(6).Select(v => max > 0 ? (int)Math.Round(58.0 * v / max) : 0)) : "",
            A: i * 6, B: now.Hour, Series: string.Join(',', u.Hours.Skip(i * 6).Take(6).Select(v => max > 0 ? Math.Max(2, (int)Math.Round(58.0 * v / max)) : 2)));
        int working = sessions.Count(s => s.State == "busy");
        int waiting = sessions.Count(s => s.State == "waiting");
        int children = codex.Count(s => s.Agent != null);
        page[23] = new("stat", "AGENTS", $"Claude {claude.Length} · Codex main sessions {codex.Length - children} · Codex subagents {children}. {working} working, {waiting} waiting. Recent Codex sessions remain for 10 minutes after a turn.",
            Value: sessions.Length.ToString(), Sub: waiting > 0 ? $"{waiting} waiting" : $"{working} working",
            Color: waiting > 0 ? "#FF7185" : working > 0 ? "#F59E0B" : "#22C55E");
        page[24] = new("clock", "Clock", "Local time and date.", new("url", Url: url), now.ToString("h:mm"), now.ToString("ddd, MMM d"), Icon: now.ToString("tt"));
        var m = Next;
        var delta = m == null ? TimeSpan.MaxValue : m.Start - now;
        bool active = m != null && m.End > now;
        page[25] = new("meet", "Next meeting", "The next Outlook meeting turns amber within 10 minutes and red as it starts.",
            active && !string.IsNullOrEmpty(m!.Link) ? new("join", Url: m.Link) : null,
            active ? m!.Start.ToString("h:mm tt") : "", active ? m!.Subject : "",
            Icon: !active ? "" : delta.TotalMinutes <= 1 ? "JOIN NOW" : delta.TotalMinutes < 60 ? $"in {Math.Ceiling(delta.TotalMinutes)} min" : "in " + Elapsed(delta),
            A: !active ? 0 : delta.TotalMinutes <= 1 ? 2 : delta.TotalMinutes <= 10 ? 1 : 0);
        page[26] = Tile.MicTile(MicStatus);
        page[27] = new("temp", "CPU / GPU temperature", "Thermal zone and NVIDIA temperatures. Bars span 30 to 100°C. CPU warnings at 85/95°C and GPU at 75/85°C.",
            new("run", File: Path.Combine(Environment.SystemDirectory, "Taskmgr.exe")), A: CpuTemp, B: GpuTemp);
        page[28] = new("sys", "CPU / RAM", "Processor and memory load.", A: Cpu, B: Ram);
        page[29] = new("present", "Presentation mode", "Whether Windows is suppressing notifications and keeping the PC awake.", new("present"), A: Presenting ? 1 : 0);
        page[30] = Monitor32();
        page[31] = new("btn", "Tools", "A fixed button.", new("page", Page: "tools"), Color: "nav", Icon: "F0E2");
        return page;
    }

    static void SpectrumTiles(Tile[] page, int count, bool preview)
    {
        int start = count > 8 ? count - 8 : Math.Max(1, count), rows = count > 8 ? 1 : 2, bars = 4 * (8 - start);
        if (bars == 0) return;
        var levels = Spectrum.Read(bars);
        if (preview) for (int b = 0; b < bars; b++)
        {
            levels[b] = (float)(0.12 + 0.8 * Math.Abs(Math.Sin(0.9 + b * 0.47)) * (1 - 0.45 * b / bars));
            levels[b + bars] = Math.Min(1, levels[b] + 0.12f);
        }
        for (int c = 0; c < bars / 4; c++) for (int r = 0; r < rows; r++)
        {
            var segments = Mural.KeySegments(levels, c, r, rows);
            page[(r + 2 - rows) * 8 + start + c] = new("eq", "Audio spectrum", "PC playback from bass on the left to treble on the right. Fills slots left over by sessions.",
                A: 4 * c, B: bars, C: r, D: rows, Series: string.Join(',', segments));
        }
    }
}
