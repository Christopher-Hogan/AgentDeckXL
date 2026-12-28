static class Checks
{
    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var scratch = Directory.CreateTempSubdirectory("deck-tests-");
        using var log = new StreamWriter(Path.Combine(dir, "checks.txt")) { AutoFlush = true };
        void Check(bool ok, string test)
        {
            if (!ok) throw new InvalidOperationException(test);
            log.WriteLine("PASS " + test);
        }
        try
        {
            var layout = new Layout(scratch.FullName);
            var d = new Dashboard(layout, "http://localhost:8765/", 20);
            Check(CpuMonitor.Measure(null, (55, 100), -1).Display == -1, "CPU needs a baseline before displaying busy time");
            d.Cpu = CpuMonitor.Measure((55, 100), (110, 200), 87);
            var system = d.Page("live", preview: true)[28];
            Check(system.A == 87 && d.Cpu.Description.Contains("87%") && d.Cpu.Description.Contains("45%"),
                "CPU key prefers utility and editor reports both measures");
            d.Cpu = CpuMonitor.Measure((0, 0), (25, 100), 123.6f);
            Check(d.Page("live", preview: true)[28].A == 100 && d.Cpu.Description.Contains("124%"),
                "CPU key caps turbo utility while editor keeps the measured value");
            d.Cpu = CpuMonitor.Measure((0, 0), (548, 1000), float.NaN);
            Check(d.Page("live", preview: true)[28].A == 45 && d.Cpu.Description.Contains("fallback"),
                "unavailable utility falls back to nearest whole busy percentage");
            Check(CpuMonitor.Measure((0, 0), (0, 0), -1).Display == -1 &&
                CpuMonitor.Measure((0, 0), (5, 10), 0).Display == 0, "CPU handles invalid intervals and true zero utility");
            d.Cpu = new();
            CheckTemperatures(d, Check);
            foreach (int state in new[] { -1, 0, 1 })
            {
                d.MicStatus = state;
                var mic = d.Page("live", preview: true)[26];
                Check(mic.Action?.T == "mic" && mic.A == state, $"live mic key binding and status {state}");
            }
            d.MicStatus = -1;
            Check(WindowsTools.DecodeInput(0x0F19) == 25 && WindowsTools.DecodeInput(0x190F) == 15,
                "32-inch input uses the low byte when the high byte differs");
            Check(WindowsTools.DecodeInput(0) == 0 && WindowsTools.DecodeInput(-241) == 0 &&
                WindowsTools.DecodeInput(0x10019) == 0 && WindowsTools.DecodeInput(0x0F11) == 0,
                "32-inch input rejects errors and unsupported sources");
            foreach (var (raw, code, label) in new[] { (3855, 15, "DP"), (6425, 25, "TB"), (-1, 0, "unknown") })
            {
                d.Input32 = WindowsTools.DecodeInput(raw);
                var key = d.Page("live", preview: true)[30];
                Check(key.A == code && key.Action?.Name == "monitor-32-input" &&
                    d.Page("tools")[25] == key, $"32-inch {label} indicator and action on both pages");
                File.WriteAllBytes(Path.Combine(dir, $"input-{label}.png"), Renderer.Encode(key));
            }
            Check(Layout.Commands.Count == 18 && Assets.Load<Dictionary<string, string[]>>("prompts.json").Count == 6, "18 commands and 6 AI prompts");
            Check(layout.Snapshot.Values.Sum(p => p.Count) == 69, "69 default button assignments");
            foreach (string page in layout.Snapshot.Keys.Prepend("live"))
            {
                var tiles = d.Page(page, preview: true);
                Renderer.Preview(tiles, Path.Combine(dir, page + ".png"));
                for (int i = 0; i < 32; i++)
                {
                    byte[] bytes = Renderer.Encode(tiles[i], true);
                    var reports = HidDeck.Reports(i, bytes).ToArray();
                    if (!reports.SelectMany(b => b.Skip(8).Take(b[4] + 256 * b[5])).SequenceEqual(bytes)
                        || reports[^1][3] != 1 || reports.Any(b => b.Length != 1024 || b[2] != i))
                        throw new Exception("Bad HID packet");
                }
                Check(tiles.Length == 32, page + " PNG, JPEG and USB packet reconstruction");
            }
            var now = DateTime.Now;
            d.Next = new("Example meeting", now.AddMinutes(4), now.AddHours(1), "https://teams.microsoft.com/meet/example", "");
            for (int n = 1; n <= 17; n++)
            {
                d.Sessions = Enumerable.Range(1, n).Select(i => new Session(i, "Project " + i, i % 2 == 0 ? "ready" : "busy", now, now, now,
                    new TailInfo { Context = 55300, Model = "claude-sonnet-4-6", Tool = "Read" })).ToArray();
                var page = d.Page("live", preview: true);
                Check(page.Count(t => t.Kind == "sess") == Math.Min(16, n) && page[25].A == 1 && page.Count(t => t.Kind == "eq") == Math.Max(0, n <= 8 ? 16 - 2 * n : 16 - n), $"layout with {n} sessions");
                if (n == 3) Renderer.Preview(page, Path.Combine(dir, "sessions.png"));
            }
            layout.Update("newpage", "extra");
            layout.Update("key", "extra", "1,0", layout.Snapshot["tools"]["0,0"]);
            Check(new Layout(scratch.FullName).Snapshot["extra"]["1,0"].Do?.Name == "join-next-meeting", "saved definitions round-trip");
            layout.Update("reset");
            Check(!layout.Snapshot.ContainsKey("extra"), "reset");
            Check(WindowsTools.Search(" \nA&B\nignore").EndsWith("A%26B"), "search encoding");
            var scanner = new UsageScanner();
            var transcript = Path.Combine(scratch.FullName, "example.jsonl");
            string Turn(string id, int output) => JsonSerializer.Serialize(new
            {
                type = "assistant",
                timestamp = DateTime.UtcNow,
                requestId = id,
                usage = new { input_tokens = 17, output_tokens = output, cache_read_input_tokens = 3 }
            });
            File.WriteAllText(transcript, new string(' ', 70000) + Turn("a", 5) + "\n" + Turn("a", 7) + "\n" + Turn("b", 12));
            scanner.Scan(scratch.FullName);
            Check(scanner.Out == 7 && scanner.Requests == 1, "deduplicate streamed turns and ignore incomplete lines");
            File.AppendAllText(transcript, "\n");
            scanner.Scan(scratch.FullName);
            Check(scanner.Out == 19 && scanner.Requests == 2 && scanner.CacheRead == 6, "incremental transcript read");
            Check(File.ReadAllText(WindowsTools.Note(d.Next, scratch.FullName)).Contains("Example meeting"), "meeting note");
            var logFile = Path.Combine(scratch.FullName, "rollout-demo.jsonl");
            string Event(string type, object payload) => JsonSerializer.Serialize(new { timestamp = now, type, payload }) + "\n";
            var id = Guid.NewGuid();
            string usageEvent = Event("event_msg", new
            {
                type = "token_count",
                info = new
                {
                    model_context_window = 200000,
                    total_token_usage = new { input_tokens = 1500, output_tokens = 123, cached_input_tokens = 1000 },
                    last_token_usage = new { total_tokens = 64000 }
                }
            });
            File.WriteAllText(logFile, Event("session_meta", new { id, cwd = @"D:\Demo\App" }) +
                Event("session_meta", new { id = Guid.NewGuid(), cwd = @"D:\Demo\Parent" }) +
                Event("event_msg", new { type = "task_started", started_at = 123 }) + usageEvent +
                Event("event_msg", new { type = "task_started", started_at = new DateTimeOffset(now).ToUnixTimeSeconds() }) +
                Event("turn_context", new { model = "gpt-5.4" }) + usageEvent + usageEvent +
                Event("response_item", new { type = "function_call", name = "Read" }));
            var monitor = new CodexMonitor(scratch.FullName);
            monitor.Scan(now);
            var active = monitor.Sessions.Single();
            Check(active.CodexId == id && active.Project == "App" && active.Tail.Tool == "Read" && active.State == "busy", "Codex identity, activity and fork boundary");
            Check(monitor.Today is { Output: 123, Input: 1500, Cached: 1000, Calls: 1 }, "Codex repeated and inherited usage excluded");
            d.Sessions = d.Sessions[..1];
            d.CodexToday = monitor.Today;
            d.CodexSessions = monitor.Sessions;
            d.Today = new(100, 70, 15, 2, Enumerable.Range(0, 24).Select(h => h == now.Hour ? 70L : 0L).ToArray());
            var mixed = d.Page("live", preview: true);
            Renderer.Preview(mixed, Path.Combine(dir, "mixed.png"));
            Check(mixed[0].Icon != mixed[1].Icon && mixed[0].Color != mixed[1].Color && mixed[16].Value == "193", "mixed session labels and output totals");
            d.CycleUsage();
            Check(d.Page("live")[16].Value == "70", "Claude-only output");
            d.CycleUsage();
            Check(d.Page("live")[16].Value == "123", "Codex-only output");
            File.AppendAllText(logFile, Event("event_msg", new { type = "task_complete" }).TrimEnd());
            monitor.Scan(now);
            Check(monitor.Sessions.Single().State == "busy", "incomplete Codex events wait for newline");
            File.AppendAllText(logFile, "\n");
            monitor.Scan(now);
            Check(monitor.Sessions.Single().State == "ready", "completed Codex turn");
            monitor.Scan(now.AddMinutes(11));
            Check(monitor.Sessions.Length == 0, "stale ready Codex session expires");
            CheckPrompts(scratch.FullName, layout, Check);
            const string project = "Workflow_Visualizer-main";
            var rootId = Guid.NewGuid();
            var childId = Guid.NewGuid();
            var nestedId = Guid.NewGuid();
            string started = Event("event_msg", new { type = "task_started", model_context_window = 200000 });
            string Child(Guid thread, Guid parent, string agent, string role) =>
                Event("session_meta", new
                {
                    id = thread,
                    cwd = @"D:\Demo\TemporaryWorktree",
                    source = new { subagent = new { thread_spawn = new { parent_thread_id = parent, agent_nickname = agent, agent_path = "/root/" + role } } }
                }) + started;
            File.WriteAllText(Path.Combine(scratch.FullName, "rollout-owner.jsonl"), Event("session_meta", new { id = rootId, cwd = @"D:\Demo\" + project }));
            File.WriteAllText(Path.Combine(scratch.FullName, "rollout-child.jsonl"), Child(childId, rootId, "Huygens", "workflow"));
            File.WriteAllText(Path.Combine(scratch.FullName, "rollout-nested.jsonl"), Child(nestedId, childId, "Pauli", "pages"));
            File.WriteAllText(Path.Combine(scratch.FullName, "rollout-fallback.jsonl"), Child(Guid.NewGuid(), Guid.NewGuid(), "", "seed"));
            var families = new CodexMonitor(scratch.FullName);
            families.Scan(now);
            var child = families.Sessions.Single(s => s.CodexId == childId);
            var nested = families.Sessions.Single(s => s.CodexId == nestedId);
            Check(child.Agent == new Subagent("Huygens", "workflow") && child.Project == project, "subagent name and inactive parent project");
            Check(nested.Project == project && nested.Agent?.Name == "Pauli", "nested agent inherits root project");
            Check(families.Sessions.Any(s => s.Agent?.Name == "seed" && s.Project == "TemporaryWorktree"), "missing parent and nickname fallback");
            var family = new Dashboard(layout, "http://localhost:8765/", 20);
            Session Demo(Session source, int percent, string status, int minutes) =>
                source with { Tail = new TailInfo { Model = "gpt-6.3", Context = percent * 2000 }, State = status, Since = now.AddMinutes(-minutes), Flash = default };
            family.CodexSessions = [
                Demo(active with {Project="StreamDeckXL"},54,"busy",8),
                Demo(active with {CodexId=rootId,Project=project},34,"busy",15),
                Demo(child,26,"busy",1), Demo(nested,25,"ready",6),
                Demo(child with {CodexId=Guid.NewGuid(),Agent=new("Dewey","seed"),Prompt=PromptKind.Question},20,"waiting",9)];
            var familyPage = family.Page("live", preview: true);
            var agentKey = familyPage.Single(t => t.Title == "Huygens");
            Check(agentKey.Color == Dashboard.AgentColor && agentKey.ParentProject == project && agentKey.Shows.Contains("workflow") &&
                agentKey.Action?.Url == $"codex://threads/{childId:D}", "subagent role, project, task and child link");
            Check(familyPage.Any(t => t.Title == project && t.Color == Dashboard.CodexColor && t.ParentProject == ""), "main session stays blue");
            Check(Renderer.ProjectLines(project) == ("Workflow", "Visualizer") &&
                Renderer.ProjectLines("StreamDeckXL") == ("Stream", "Deck XL") &&
                Renderer.ProjectLines("icx-factory-story-studio") == ("icx factory", "story studio"),
                "project labels wrap on word boundaries without changing session titles");
            foreach (var (state, color) in new[] { ("busy", "#FFBA38"), ("ready", "#40E49C"), ("waiting", "#FF7185"), ("stopped", "#FF7185") })
            {
                var example = agentKey with { Value = state, Sub = "12h30m", A = 100 };
                using var ms = new MemoryStream(Renderer.Encode(example));
                using var key = new Bitmap(ms);
                bool Is(int x, int y, string hex) => key.GetPixel(x, y).ToArgb() == ColorTranslator.FromHtml(hex).ToArgb();
                bool symbol = state switch
                {
                    "busy" => Is(9, 84, "#080E18") && Is(15, 79, color),
                    "ready" => Is(10, 88, "#080E18") && Is(10, 79, color),
                    "waiting" => Is(8, 84, "#080E18") && Is(12, 84, color),
                    _ => Is(12, 84, "#080E18") && Is(15, 79, "#080E18")
                };
                Check(Is(1, 12, Dashboard.AgentColor) && Is(1, 48, "#101925") && Is(1, 84, color) && symbol,
                    state + " session header, project panel and status band with icon");
            }
            Renderer.Preview(familyPage, Path.Combine(dir, "subagents.png"));
            family.Sessions = Enumerable.Range(1, 5).Select(i => new Session(i, "Project " + i, "ready", now, now, default, new TailInfo())).ToArray();
            var compact = family.Page("live");
            Check(compact.Count(t => t.ParentProject == project) == 3 && compact.All(t => t.Kind != "act"), "compact layout retains project on all subagent keys");
            using (var strip = new Bitmap(5 * 96 + 4 * 12, 96))
            {
                using (var g = Graphics.FromImage(strip))
                {
                    g.Clear(Color.Black);
                    for (int i = 0; i < 5; i++)
                    {
                        using var ms = new MemoryStream(Renderer.Encode(familyPage[i]));
                        using var key = new Bitmap(ms);
                        g.DrawImageUnscaled(key, i * 108, 0);
                    }
                }
                strip.Save(Path.Combine(dir, "agent-keys.png"), System.Drawing.Imaging.ImageFormat.Png);
            }
            WindowsTools.Ports(true);
            Check(true, "read-only port inspection");
            var recovery = new RecoveryPolicy();
            Check(!recovery.RecordFault(1, false, true) && !recovery.RecordFault(2, true, false),
                "no escalation on missing hardware or non-write errors");
            Check(!recovery.RecordFault(10, true, true) && !recovery.RecordFault(20, true, true) &&
                recovery.RecordFault(30, true, true), "three verified write faults trigger recovery");
            Check(!recovery.RecordFault(31, true, false), "non-write errors never trigger escalation");
            Check(!recovery.ReserveRestart(40, "other", true) &&
                !recovery.ReserveRestart(40, RecoveryTarget.Serial, false), "absent or wrong XL excluded");
            Check(recovery.ReserveRestart(40, RecoveryTarget.Serial, true) &&
                !recovery.ReserveRestart(300039, RecoveryTarget.Serial, true), "five minute automatic cooldown");
            Check(recovery.ReserveRestart(300040, RecoveryTarget.Serial, true) &&
                !recovery.ReserveRestart(700000, RecoveryTarget.Serial, true) &&
                recovery.ReserveRestart(3600040, RecoveryTarget.Serial, true), "two automatic attempts per rolling hour");
            Check(!recovery.ReserveRestart(3600050, RecoveryTarget.Serial, true, true) &&
                recovery.ReserveRestart(3630040, RecoveryTarget.Serial, true, true), "manual restart debounced");
            var occasional = new RecoveryPolicy();
            Check(!occasional.RecordFault(10, true, true) && !occasional.RecordFault(20, true, true) &&
                !occasional.RecordFault(91000, true, true), "old errors expire after 90 seconds");
        }
        finally { scratch.Delete(true); }
    }

    static void CheckTemperatures(Dashboard d, Action<bool, string> check)
    {
        const int green = 0x22C55E, yellow = 0xF59E0B, red = 0xEF4444, empty = 0x1F2937;
        void Sample(int seconds, int cpu, int gpu) => d.Temperatures.Update(cpu, gpu, seconds * 1000L);
        void Bars(int cpu, int gpu, string reason)
        {
            var tile = d.Page("live", preview: true)[27];
            using var stream = new MemoryStream(Renderer.Encode(tile));
            using var image = new Bitmap(stream);
            int ColorAt(int y) => image.GetPixel(12, y).ToArgb() & 0xFFFFFF;
            check(ColorAt(35) == cpu && ColorAt(80) == gpu, reason);
        }
        Sample(0, 84, 79);
        Bars(green, green, "CPU and GPU below yellow thresholds");
        Sample(5, 85, 80);
        Bars(yellow, yellow, "CPU and GPU yellow thresholds");
        Sample(10, 95, 85);
        for (int t = 15; t <= 35; t += 5) Sample(t, 99, 86);
        Sample(39, 95, 85);
        Bars(yellow, yellow, "brief heat remains yellow through 29 seconds");
        Sample(40, 95, 85);
        Bars(red, red, "unchanged readings turn red at 30 seconds");
        Sample(45, 94, 85);
        Sample(50, 95, 85);
        Bars(yellow, red, "CPU cooling resets only its timer");
        Sample(55, 100, -1);
        Bars(red, empty, "CPU immediate red and unavailable GPU");
        Sample(60, -1, 85);
        Bars(empty, yellow, "missing GPU sample broke its streak");
        Sample(65, 95, 87);
        Bars(yellow, red, "GPU immediate red and CPU timer restarted");
        Sample(105, 95, 85);
        Bars(yellow, yellow, "sleep gap does not count toward sustained heat");
        Sample(110, -1, -1);
    }

    static void CheckPrompts(string folder, Layout layout, Action<bool, string> check)
    {
        var now = DateTime.Now;
        var id = Guid.NewGuid();
        string dir = Directory.CreateDirectory(Path.Combine(folder, "prompt-tests")).FullName;
        string file = Path.Combine(dir, "rollout-input.jsonl");
        var monitor = new CodexMonitor(dir, dir);
        void Append(string type, object payload) => File.AppendAllText(file,
            JsonSerializer.Serialize(new { timestamp = DateTime.Now, type, payload }) + "\n");
        void Tool(string name, string call) => Append("response_item", new { type = "function_call", name, call_id = call });
        void Output(string call, string output) => Append("response_item", new { type = "function_call_output", call_id = call, output });
        Session Current()
        {
            monitor.Scan(DateTime.Now);
            return monitor.Sessions.Single();
        }
        void Signal(string provider, string hook, string tool)
        {
            using var stream = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(new
                { session_id = id, hook_event_name = hook, tool_name = tool, tool_input = new { command = "private" } }));
            PromptSignals.Receive(provider, stream, dir);
        }
        Append("session_meta", new { id, cwd = @"D:\Demo\Input" });
        Append("event_msg", new { type = "task_started" });
        Tool("request_user_input_async", "call_abc");
        Output("call_abc", "{\"accepted\":true}");
        Tool("Read", "other");
        Output("other", "ok");
        check(Current() is { State: "waiting", Prompt: PromptKind.Question }, "async Codex question survives acceptance and other work");
        void Reply(string call) => Append("response_item", new { type = "message", role = "user", content = new[]
            { new { type = "input_text", text = "<send_user_message_question_reply>\n[{\"questionItemId\":\"[\\\"request_user_input_async\\\",\\\"" + call + "\\\",0]\"}]\n</send_user_message_question_reply>" } } });
        Reply("call_abcdef");
        check(Current().State == "waiting", "unrelated reply does not clear a pending question");
        Reply("call_abc");
        check(Current().State == "busy", "matching async answer clears the prompt");
        Tool("request_user_input", "sync");
        check(Current().Prompt == PromptKind.Question, "synchronous Codex question");
        Output("sync", "done");
        Tool("request_permissions", "approve");
        check(Current().Prompt == PromptKind.Approval, "explicit Codex approval request");
        Output("approve", "denied");
        check(Current().State == "busy", "denied request resumes monitoring");
        Tool("exec_command", "run");
        Thread.Sleep(25);
        Signal("codex", "PermissionRequest", "Bash");
        check(Current().Prompt == PromptKind.Approval, "Codex permission hook");
        Thread.Sleep(25);
        Output("run", new string('a', 70000));
        check(Current().State == "busy", "tool result clears hook and skips large output");
        Append("event_msg", new { type = "task_complete", last_agent_message = "Which project?" });
        check(Current().Prompt == PromptKind.Question, "Codex final question");
        Append("event_msg", new { type = "task_started" });
        check(Current().State == "busy", "new turn clears previous question");
        Tool("request_user_input_async", "cancelled");
        Append("event_msg", new { type = "turn_aborted" });
        check(Current().State == "stopped", "abort clears pending question");
        string transcript = Path.Combine(dir, "claude.jsonl");
        var claude = new Session(1, "Claude Project", "busy", now.AddMinutes(-1), now.AddMinutes(-2), default, new TailInfo());
        Session Claude() => PromptDetection.Claude(claude with { Tail = UsageScanner.ReadTail(transcript, 600000) }, dir, id, DateTime.UtcNow);
        void ClaudeEntry(string type, object part) => File.AppendAllText(transcript, JsonSerializer.Serialize(new
            { type, timestamp = DateTime.Now, message = new { role = type, content = new[] { part }, usage = new { input_tokens = 20 } } }) + "\n");
        ClaudeEntry("assistant", new { type = "tool_use", id = "a", name = "AskUserQuestion" });
        check(Claude().Prompt == PromptKind.Question, "Claude AskUserQuestion");
        ClaudeEntry("user", new { type = "tool_result", tool_use_id = "a" });
        check(Claude().State == "busy", "Claude question cleared by tool result");
        ClaudeEntry("assistant", new { type = "tool_use", id = "b", name = "ExitPlanMode" });
        check(Claude().Prompt == PromptKind.Approval, "Claude plan approval");
        ClaudeEntry("assistant", new { type = "tool_use", id = "c", name = "Bash" });
        check(Claude().State == "busy", "normal command does not imply approval");
        Thread.Sleep(25);
        Signal("claude", "PermissionRequest", "Bash");
        var approval = Claude();
        check(approval.Prompt == PromptKind.Approval, "Claude permission hook");
        check(Directory.GetFiles(Path.Combine(dir, "prompts")).All(path => File.ReadAllText(path) == "Approval"), "no tool arguments persisted");
        Thread.Sleep(25);
        ClaudeEntry("user", new { type = "tool_result", tool_use_id = "c" });
        check(Claude().State == "busy", "Claude tool result clears approval");
        Signal("claude", "Elicitation", "");
        Signal("claude", "ElicitationResult", "");
        check(Claude().State == "busy", "Claude elicitation clears");
        ClaudeEntry("assistant", new { type = "text", text = "Which file?" });
        claude = claude with { State = "ready", Since = DateTime.Now };
        check(Claude().Prompt == PromptKind.Question, "Claude final question");
        var d = new Dashboard(layout, "http://localhost:8765/", 20)
        {
            Sessions = [claude with { State = "busy" }, approval],
            CodexSessions = [Current() with { State = "waiting", Prompt = PromptKind.Question, Flash = default }]
        };
        var page = d.Page("live", preview: true);
        check(page[0].Value == "waiting" && page[8].Value == "Approval" && page[9].Value == "Question" &&
            page[23].Sub == "2 waiting" && page[23].Value == "3", "pending prompts first, reason key and waiting count");
    }
}
