// Reads local lifecycle and usage fields only. Never persist messages, arguments or tool output.
sealed class CodexMonitor(string directory, string? signalFolder = null)
{
    readonly Dictionary<string, Rollout> files = new(StringComparer.OrdinalIgnoreCase);
    readonly byte[] buffer = new byte[65536];
    DateTime day, catalogAt;
    public Usage Today { get; private set; } = Usage.Empty;
    public Session[] Sessions { get; private set; } = [];

    static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static long Number(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n) ? n : 0;

    public void Scan(DateTime now)
    {
        if (now.Date != day) { files.Clear(); day = now.Date; catalogAt = default; }
        if (now >= catalogAt)
        {
            catalogAt = now.AddSeconds(4);
            if (Directory.Exists(directory))
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles("rollout-*.jsonl", options))
                    if (file.LastWriteTime >= day.AddMinutes(-30) && !files.ContainsKey(file.FullName))
                        files[file.FullName] = new();
            }
        }
        foreach (var (path, state) in files.ToArray())
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var roll = stream.Length < state.Offset ? files[path] = new() : state;
                if (stream.Length > roll.Offset) ReadAppended(stream, roll);
            }
            catch (FileNotFoundException) { files.Remove(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var unique = files.Values.Where(x => x.Id != Guid.Empty).DistinctBy(x => x.Id).ToArray();
        var hours = new long[24];
        foreach (var r in unique) for (int h = 0; h < 24; h++) hours[h] += r.Hours[h];
        Today = new(unique.Sum(x => x.Input), hours.Sum(), unique.Sum(x => x.Cached), unique.Sum(x => x.Calls), hours);
        // A finished parent can still identify a running child. Resolve before filtering by age.
        var byId = unique.ToDictionary(x => x.Id);
        Sessions = unique.Where(x => x.Visible(now)).OrderByDescending(x => x.Last).Select(x => x.AsSession(byId, signalFolder)).ToArray();
    }

    // Only commit a complete line. Re-read a partial final event after the writer appends.
    void ReadAppended(FileStream stream, Rollout roll)
    {
        stream.Position = roll.Offset;
        using var pending = new MemoryStream();
        int n;
        while ((n = stream.Read(buffer)) > 0)
        {
            int start = 0;
            while (start < n)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, n - start);
                if (end < 0) { pending.Write(buffer, start, n - start); break; }
                pending.Write(buffer, start, end - start);
                roll.Offset = stream.Position - n + end + 1;
                var bytes = pending.GetBuffer().AsMemory(0, (int)pending.Length);
                try
                {
                    // Skip large message bodies and tool results without decoding their content.
                    var head = bytes.Span[..Math.Min(bytes.Length, 512)];
                    if (head.IndexOf("\"response_item\""u8) < 0 || head.IndexOf("\"function_call\""u8) >= 0 ||
                        head.IndexOf("\"custom_tool_call\""u8) >= 0 || roll.NeedsReply(head))
                    {
                        using var json = JsonDocument.Parse(bytes);
                        roll.Accept(json.RootElement, day);
                    }
                    else if (head.IndexOf("\"function_call_output\""u8) >= 0 || head.IndexOf("\"custom_tool_call_output\""u8) >= 0)
                        roll.NoteOutput(head);
                }
                catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException) { }
                pending.SetLength(0);
                start = end + 1;
            }
        }
    }

    sealed class Rollout
    {
        public long Offset, Input, Cached;
        public int Calls;
        public readonly long[] Hours = new long[24];
        public Guid Id;
        public DateTime Last;
        DateTime created, since, flash;
        DateTime resolved;
        readonly Dictionary<string, (PromptKind Kind, bool Async, DateTime At)> prompts = [];
        bool finalQuestion;
        string project = "Codex", model = "", tool = "", state = "";
        long window, context;
        bool inherited, subagent;
        Guid parentId;
        string nickname = "", assignment = "";
        (long input, long output, long cached) previous;

        public bool Visible(DateTime now) => state != "" &&
            now - Last <= TimeSpan.FromMinutes(state == "busy" ? 30 : 10);

        public bool NeedsReply(ReadOnlySpan<byte> head) => prompts.Count > 0 &&
            (head.IndexOf("\"function_call_output\""u8) >= 0 || head.IndexOf("\"custom_tool_call_output\""u8) >= 0 ||
            (head.IndexOf("\"message\""u8) >= 0 && head.IndexOf("\"user\""u8) >= 0));

        public void NoteOutput(ReadOnlySpan<byte> head)
        {
            // A result supersedes an approval signal. Read only the timestamp, even for huge tool outputs.
            var reader = new Utf8JsonReader(head, isFinalBlock: false, state: default);
            while (reader.Read())
                if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals("timestamp"u8) &&
                    reader.Read() && reader.TryGetDateTimeOffset(out var stamp))
                {
                    resolved = stamp.LocalDateTime;
                    return;
                }
        }

        public Session AsSession(Dictionary<Guid, Rollout> byId, string? folder)
        {
            var owner = this;
            // Fall back to the child's working folder if its parent isn't in today's files.
            if (subagent)
            {
                var seen = new HashSet<Guid> { Id };
                while (owner.subagent && byId.TryGetValue(owner.parentId, out var parent) && seen.Add(parent.Id))
                    owner = parent;
            }
            string name = nickname.Length > 0 ? nickname : assignment.Length > 0 ? assignment : "Agent " + Id.ToString("N")[..4];
            var session = new Session(0, owner.project, state, since, created, flash,
                new TailInfo { Model = model, Context = context, Tool = tool }, Id, window,
                subagent ? new Subagent(name, assignment) : null);
            if (folder != null) session = PromptSignals.Apply(session, folder, "codex", Id, resolved);
            if (session.Prompt != PromptKind.None) return session;
            if (prompts.Count > 0)
            {
                var first = prompts.Values.MinBy(x => x.At);
                return session.Waiting(first.Kind, first.At);
            }
            return finalQuestion ? session.Waiting(PromptKind.Question, since) : session;
        }

        public void Accept(JsonElement row, DateTime day)
        {
            if (!row.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object ||
                !row.TryGetProperty("timestamp", out var time) || !time.TryGetDateTimeOffset(out var stamp)) return;
            var when = stamp.LocalDateTime;
            var kind = Text(row, "type");
            var type = Text(p, "type");
            if (kind == "session_meta")
            {
                // Forks may include an entire parent transcript after their own metadata.
                if (Id != Guid.Empty) { inherited = true; return; }
                if (!Guid.TryParse(Text(p, "id"), out Id)) return;
                created = DateTimeOffset.TryParse(Text(p, "timestamp"), out var start) ? start.LocalDateTime : when;
                string folder = Path.GetFileName(Path.TrimEndingDirectorySeparator(Text(p, "cwd")));
                if (folder.Length != 0) project = folder;
                subagent = Text(p, "thread_source") == "subagent";
                Guid.TryParse(Text(p, "parent_thread_id"), out parentId);
                if (p.TryGetProperty("source", out var src) && src.ValueKind == JsonValueKind.Object &&
                    src.TryGetProperty("subagent", out var sub))
                {
                    subagent = true;
                    if (sub.ValueKind == JsonValueKind.Object && sub.TryGetProperty("thread_spawn", out var spawn))
                    {
                        if (Guid.TryParse(Text(spawn, "parent_thread_id"), out var parent)) parentId = parent;
                        nickname = Text(spawn, "agent_nickname");
                        assignment = Text(spawn, "agent_path").TrimEnd('/').Split('/').Last();
                    }
                }
                return;
            }
            if (Id == Guid.Empty) return;
            if (kind == "event_msg" && type is "task_started" or "turn_started")
            {
                var seconds = Number(p, "started_at");
                if (inherited && seconds > 0 && seconds < new DateTimeOffset(created).ToUnixTimeSeconds()) return;
                inherited = false;
                resolved = since = Last = when;
                prompts.Clear(); finalQuestion = false;
                state = "busy"; tool = ""; flash = default;
                if (Number(p, "model_context_window") > 0) window = Number(p, "model_context_window");
                return;
            }
            if (inherited) return;
            if (kind == "turn_context") { if (Text(p, "model") is { Length: > 0 } m) model = m; return; }
            if (kind == "response_item" && state == "busy")
            {
                string call = Text(p, "call_id");
                if (type is "function_call" or "custom_tool_call")
                {
                    tool = Text(p, "name");
                    if (call.Length > 0 && tool is "request_user_input" or "request_user_input_async" or "request_permissions")
                        prompts[call] = (tool == "request_permissions" ? PromptKind.Approval : PromptKind.Question,
                            tool == "request_user_input_async", when);
                }
                if (type is "function_call_output" or "custom_tool_call_output")
                {
                    resolved = when;
                    if (prompts.TryGetValue(call, out var pending) &&
                        (!pending.Async || !Regex.IsMatch(Text(p, "output"), "\"accepted\"\\s*:\\s*true")))
                        prompts.Remove(call);
                }
                if (type == "message" && Text(p, "role") == "user" && p.TryGetProperty("content", out var parts)
                    && parts.ValueKind == JsonValueKind.Array)
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        var reply = Text(part, "text");
                        if (!reply.StartsWith("<send_user_message_question_reply>", StringComparison.Ordinal)) continue;
                        foreach (var id in prompts.Keys.ToArray())
                            if (reply.Contains("\"" + id + "\"") || reply.Contains("\\\"" + id + "\\\"")) prompts.Remove(id);
                    }
                }
                if (type == "reasoning") tool = "";
                Last = when;
            }
            if (kind != "event_msg") return;
            if (type is "task_complete" or "turn_complete" or "turn_aborted" or "task_aborted")
            {
                since = Last = when;
                flash = when.AddSeconds(20);
                state = type.EndsWith("aborted") ? "stopped" : "ready";
                prompts.Clear();
                finalQuestion = state == "ready" && PromptDetection.EndsInQuestion(Text(p, "last_agent_message"));
                return;
            }
            if (type != "token_count" || !p.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object ||
                !info.TryGetProperty("total_token_usage", out var total)) return;

            if (Number(info, "model_context_window") > 0) window = Number(info, "model_context_window");
            if (info.TryGetProperty("last_token_usage", out var recent)) context = Number(recent, "total_tokens");
            var current = (input: Number(total, "input_tokens"), output: Number(total, "output_tokens"), cached: Number(total, "cached_input_tokens"));
            if (current == previous) return;
            var prior = previous;
            previous = current;
            if (when.Date != day) return;
            Last = when;
            // Lifetime counters include earlier turns and cached input. Add only the delta
            // for this request, using its last usage if the counters were reset.
            bool reset = current.input < prior.input || current.output < prior.output || current.cached < prior.cached;
            long input = reset ? Number(recent, "input_tokens") : current.input - prior.input;
            long output = reset ? Number(recent, "output_tokens") : current.output - prior.output;
            long cached = reset ? Number(recent, "cached_input_tokens") : current.cached - prior.cached;
            if (input == 0 && output == 0) return;
            Input += input; Cached += Math.Min(input, cached);
            Hours[when.Hour] += output;
            Calls++;
        }
    }
}
