using System.Runtime.InteropServices;
using System.Net;
using System.ComponentModel;

static class WindowsTools
{
    [DllImport("iphlpapi.dll")] static extern int GetExtendedTcpTable(nint table, ref int length, bool sort, int family, int type, int reserved);
    [DllImport("ntdll.dll")] static extern int NtQueryInformationProcess(nint process, int info, [Out] nint[] data, int size, out int returned);
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();

    public static void Focus(int pid)
    {
        for (int i = 0; i < 8 && pid > 0; i++)
        {
            using var process = Process.GetProcessById(pid);
            if (process.MainWindowHandle != 0) { Input.Focus(process.MainWindowHandle); return; }
            var info = new nint[6];
            if (NtQueryInformationProcess(process.Handle, 0, info, info.Length * IntPtr.Size, out _) != 0) break;
            pid = (int)info[5];
        }
    }
    public static void Chord(string shortcut)
    {
        var codes = shortcut.ToLowerInvariant().Split('+').Select(key => key switch
        {
            "ctrl" => 17,
            "shift" => 16,
            "alt" => 18,
            "win" => 91,
            "left" => 37,
            "up" => 38,
            "right" => 39,
            "down" => 40,
            _ => (int)char.ToUpperInvariant(key[0])
        }).ToArray();
        Input.Chord(codes[..^1], codes[^1]);
    }
    // TCP_TABLE_OWNER_PID_LISTENER with MIB_TCPROW_OWNER_PID or MIB_TCP6ROW_OWNER_PID.
    static IEnumerable<(int port, int pid)> Listeners(int family)
    {
        int length = 0;
        GetExtendedTcpTable(0, ref length, false, family, 3, 0);
        var table = Marshal.AllocHGlobal(length);
        try
        {
            int error = GetExtendedTcpTable(table, ref length, false, family, 3, 0);
            if (error != 0) throw new Win32Exception(error);
            int stride = family == 2 ? 24 : 56;
            for (int i = 0; i < Marshal.ReadInt32(table); i++)
            {
                var row = table + 4 + i * stride;
                int port = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(row, family == 2 ? 8 : 20));
                if (port is 8080 or 8090) yield return (port, Marshal.ReadInt32(row, stride - 4));
            }
        }
        finally { Marshal.FreeHGlobal(table); }
    }
    public static string Ports(bool dryRun = false)
    {
        List<string> report = [];
        foreach (var (port, pid) in Listeners(2).Concat(Listeners(23)).DistinctBy(v => v.pid).ToList())
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                _ = p.Handle;
                var name = p.ProcessName.ToLowerInvariant();
                if (name is not ("java" or "javaw")) report.Add($"{port} held by {name}, left alone");
                else if (dryRun) report.Add($"{port} would stop {name}");
                else { p.Kill(); report.Add($"{port} stopped {name} ({pid})"); }
            }
            catch (Exception e) { report.Add($"{port} left alone ({e.Message})"); }
        }
        return report.Count == 0 ? "Nothing is listening on ports 8080 or 8090." : string.Join(", ", report);
    }

    public static void Launch(string file, string arguments = "", string directory = "")
    {
        using var p = Process.Start(new ProcessStartInfo(file, arguments ?? "") { UseShellExecute = true, WorkingDirectory = directory });
    }
    public static void Join(string url)
    {
        try { Launch(Regex.Replace(url, @"^https://teams\.microsoft\.com", "msteams:", RegexOptions.IgnoreCase)); }
        catch { Launch(url); }
    }
    public static string Search(string text)
    {
        var q = text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return q == null ? "https://docs.mendix.com/" : "https://www.google.com/search?q=" + Uri.EscapeDataString("site:docs.mendix.com " + q[..Math.Min(200, q.Length)]);
    }
    public static string Note(Meeting? m, string folder)
    {
        var title = string.IsNullOrEmpty(m?.Subject) ? "Notes" : m.Subject;
        string safe = Regex.Replace(Regex.Replace(title, @"[\\/:*?""<>|]", " "), @"\s+", " ").Trim();
        if (safe.Length > 80) safe = safe[..80].Trim();
        Directory.CreateDirectory(folder);
        var now = DateTime.Now;
        var file = Path.Combine(folder, $"{now:yyyy-MM-dd HHmm} {safe}.md");
        if (!File.Exists(file))
        {
            using var writer = new StreamWriter(new FileStream(file, FileMode.CreateNew, FileAccess.Write));
            writer.WriteLine($"# {title}\n\n**Date:** {now:yyyy-MM-dd HH:mm}  \n**Attendees:** {m?.Attendees}\n\n## Goals\n- \n\n## Notes\n- \n\n## Decisions\n- \n\n## Action items\n- [ ]\n");
        }
        return file;
    }
    static async Task<int> MonitorTool(string args)
    {
        using var p = Process.Start(new ProcessStartInfo(@"D:\DevTools\controlmymonitor\ControlMyMonitor.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
        return p.ExitCode;
    }
    static readonly SemaphoreSlim inputGate = new(1, 1);
    // VCP 60 uses the low byte. The U3225QE can return 0x0F19 after DP -> TB.
    public static int DecodeInput(int raw) => raw is < 0 or > 0xffff ? 0 : (raw & 0xff) switch
    {
        15 => 15,
        25 => 25,
        _ => 0
    };
    static async Task<int> ReadInput32(int expected = 0)
    {
        // DDC may briefly disappear when the monitor renegotiates the video link.
        int current = 0;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (attempt > 0 || expected != 0) await Task.Delay(750);
            int raw = await MonitorTool("/GetValue DEL436E 60");
            current = DecodeInput(raw);
            if (current != 0 && (expected == 0 || current == expected)) return current;
            if (attempt == 5) AppLog.Write($"32-inch input read 0x{raw:X}, expected {expected} after retries.");
        }
        return current;
    }

    public static async Task RefreshInput32(Dashboard dashboard)
    {
        if (!await inputGate.WaitAsync(0)) return;
        try { dashboard.Input32 = await ReadInput32(); }
        catch { dashboard.Input32 = 0; throw; }
        finally { inputGate.Release(); }
    }

    public static async Task MonitorCommand(string name, Dashboard dashboard)
    {
        if (name == "monitor-32-input")
        {
            if (dashboard.Input32 == -1) return;
            await inputGate.WaitAsync();
            try
            {
                dashboard.Input32 = -1;
                int current = await ReadInput32();
                if (current == 0) throw new IOException("Cannot read the 32-inch monitor input.");
                int target = current == 25 ? 15 : 25;
                await MonitorTool($"/SetValue DEL436E 60 {target}");
                current = await ReadInput32(target);
                dashboard.Input32 = current;
                if (current != target) throw new IOException("Could not confirm the 32-inch monitor input change.");
                AppLog.Write($"32-inch input confirmed: {(current == 25 ? "TB" : "DP")}");
            }
            finally
            {
                if (dashboard.Input32 == -1) dashboard.Input32 = 0;
                inputGate.Release();
            }
        }
        else if (name is "monitors-dim" or "monitors-bright")
        {
            foreach (var id in new[] { "DEL4308", "DEL436E" }) await MonitorTool($"/ChangeValue {id} 10 {(name == "monitors-dim" ? -10 : 10)}");
        }
        else
        {
            const string id = "DEL4308";
            int current = await MonitorTool($"/GetValue {id} 60");
            await MonitorTool($"/SetValue {id} 60 {((current & 255) == 25 ? 15 : 25)}");
        }
    }
}
