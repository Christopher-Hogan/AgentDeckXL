// Passive hook entry point. No approval decision, output, launch or dashboard control.
static class PromptSignals
{
    static string Marker(string folder, string provider, Guid id) => Path.Combine(folder, "prompts", $"{provider}-{id:N}.state");

    public static void Receive(string provider, Stream input, string folder)
    {
        if (provider is not ("claude" or "codex")) return;
        using var json = JsonDocument.Parse(input);
        var data = json.RootElement;
        if (!Guid.TryParse(PromptDetection.Text(data, "session_id"), out var id)) return;
        if (provider == "codex" && Guid.TryParse(PromptDetection.Text(data, "agent_id"), out var child)) id = child;
        string name = PromptDetection.Text(data, "tool_name");
        PromptKind kind;
        switch (PromptDetection.Text(data, "hook_event_name"))
        {
            case "PermissionRequest":
                kind = name == "AskUserQuestion" ? PromptKind.Question : PromptKind.Approval;
                break;
            case "PreToolUse" when name is "AskUserQuestion" or "ExitPlanMode":
                kind = name == "AskUserQuestion" ? PromptKind.Question : PromptKind.Approval;
                break;
            case "Elicitation": kind = PromptKind.Question; break;
            case "Notification" when PromptDetection.Text(data, "notification_type") == "permission_prompt":
                kind = PromptKind.Approval;
                break;
            case "ElicitationResult": case "PostToolUse": case "PostToolUseFailure": kind = PromptKind.None; break;
            default: return;
        }
        string path = Marker(folder, provider, id);
        if (kind == PromptKind.None) { File.Delete(path); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, kind.ToString());
    }

    public static Session Apply(Session session, string folder, string provider, Guid id, DateTime resolved)
    {
        if (session.State is not ("busy" or "waiting") || id == Guid.Empty) return session;
        try
        {
            string path = Marker(folder, provider, id);
            if (!File.Exists(path)) return session;
            var stamp = File.GetLastWriteTime(path);
            if (stamp <= resolved || stamp < session.Started || stamp < DateTime.Now.AddHours(-12)) return session;
            if (Enum.TryParse<PromptKind>(File.ReadAllText(path), out var kind))
                return session.Waiting(kind, stamp);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return session;
    }
}
