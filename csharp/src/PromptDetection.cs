// Derive attention state locally. Never retain message bodies, questions or answers.
static class PromptDetection
{
    public static bool EndsInQuestion(string text)
    {
        var line = text.AsSpan().TrimEnd();
        while (line.Length > 0 && line[^1] is '*' or '_') line = line[..^1];
        return line.Length > 0 && line[^1] is '?' or '？';
    }

    public static string Text(JsonElement item, string field) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(field, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    // Only consider the latest conversational entry, skipping tool progress and sidechains.
    public static PromptKind ClaudeTail(string[] lines, out DateTime lastReply)
    {
        lastReply = default;
        for (int i = lines.Length - 1; i >= 0; --i)
        {
            string line = lines[i];
            if (!line.Contains("\"message\"") || !(line.Contains("\"assistant\"") || line.Contains("\"user\""))) continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                var entry = json.RootElement;
                if (entry.ValueKind != JsonValueKind.Object ||
                    (entry.TryGetProperty("isSidechain", out var side) && side.ValueKind == JsonValueKind.True) ||
                    !entry.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object) continue;
                if (Text(entry, "type") == "user")
                {
                    if (DateTimeOffset.TryParse(Text(entry, "timestamp"), out var stamp)) lastReply = stamp.LocalDateTime;
                    return PromptKind.None;
                }
                if (Text(entry, "type") != "assistant" || !msg.TryGetProperty("content", out var content) ||
                    content.ValueKind != JsonValueKind.Array) continue;
                if (DateTimeOffset.TryParse(Text(entry, "timestamp"), out var at)) lastReply = at.LocalDateTime;
                foreach (var part in content.EnumerateArray().Reverse())
                {
                    if (Text(part, "type") == "text")
                        return EndsInQuestion(Text(part, "text")) ? PromptKind.Question : PromptKind.None;
                    if (Text(part, "type") == "tool_use")
                        return Text(part, "name") switch
                        {
                            "AskUserQuestion" => PromptKind.Question,
                            "ExitPlanMode" => PromptKind.Approval,
                            _ => PromptKind.None
                        };
                }
                return PromptKind.None;
            }
            catch (JsonException) { } // A tail can start or end inside a record.
        }
        return PromptKind.None;
    }

    public static Session Claude(Session session, string folder, Guid id, DateTime stamp)
    {
        var tail = session.Tail;
        var resolved = tail.LastReply > session.Since ? tail.LastReply : session.Since;
        var signal = PromptSignals.Apply(session, folder, "claude", id, resolved);
        if (signal.Prompt != PromptKind.None) return signal;
        if (session.State is "waiting" or "needs_input" or "needs-input" or "awaiting_input" or "permission_prompt")
            return session.Waiting(tail.Prompt != PromptKind.None ? tail.Prompt :
                session.State == "permission_prompt" ? PromptKind.Approval : PromptKind.Input, session.Since);
        bool questionTool = tail.Tool is "AskUserQuestion" or "ExitPlanMode";
        if (tail.Prompt == PromptKind.None || (questionTool && session.State != "busy") ||
            (!questionTool && session.State != "ready")) return session;
        var asked = tail.LastReply == default ? stamp.ToLocalTime() : tail.LastReply;
        if (asked < session.Started || asked < session.Since.AddSeconds(-5)) return session;
        return session.Waiting(tail.Prompt, asked);
    }
}
