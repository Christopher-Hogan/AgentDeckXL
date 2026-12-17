using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.ComponentModel;

sealed class HidDeck : IDisposable
{
    [DllImport("hid.dll")] static extern void HidD_GetHidGuid(out Guid guid);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_List_SizeW(out int length, ref Guid guid, string? device, int flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_Interface_ListW(ref Guid guid, string? device, [Out] char[] buffer, int length, int flags);
    [DllImport("hid.dll", SetLastError = true)] static extern bool HidD_GetFeature(SafeFileHandle handle, [Out, In] byte[] buffer, int length);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFileW(string path, uint access, int share, nint security, int creation, uint flags, nint template);

    // Overlapped handles allow FileStream cancellation to reach pending device I/O.
    static FileStream Open(string path)
    {
        var handle = CreateFileW(path, 0xc0000000, 3, 0, 3, 0x40000000, 0);
        if (handle.IsInvalid) throw new Win32Exception();
        try { return new FileStream(handle, FileAccess.ReadWrite, 1, true); }
        catch { handle.Dispose(); throw; }
    }
    static string Feature(FileStream stream, byte report, int offset)
    {
        byte[] data = new byte[32];
        data[0] = report;
        return HidD_GetFeature(stream.SafeFileHandle, data, data.Length)
            ? System.Text.Encoding.ASCII.GetString(data, offset, data.Length - offset).TrimEnd('\0', ' ') : "";
    }
    public static HidDeck? Find(string serial)
    {
        HidD_GetHidGuid(out var guid);
        if (CM_Get_Device_Interface_List_SizeW(out int size, ref guid, null, 0) != 0) return null;
        var buffer = new char[size];
        if (CM_Get_Device_Interface_ListW(ref guid, null, buffer, size, 0) != 0) return null;
        foreach (var path in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!path.Contains(@"hid#vid_0fd9", StringComparison.OrdinalIgnoreCase)) continue;
            if (serial == RecoveryTarget.Serial && !path.Contains(@"hid#vid_0fd9&pid_006c#", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var probe = Open(path);
                if (Feature(probe, 6, 2) == serial) return new HidDeck(path, Feature(probe, 5, 6));
            }
            catch (Win32Exception) { continue; }
        }
        return null;
    }
    readonly FileStream read, write;
    public readonly string Firmware;
    HidDeck(string path, string firmware)
    {
        Firmware = firmware;
        read = Open(path);
        try { write = Open(path); } catch { read.Dispose(); throw; }
    }
    public static IEnumerable<byte[]> Reports(int key, byte[] jpeg)
    {
        for (int offset = 0, part = 0; offset < jpeg.Length; offset += 1016, part++)
        {
            int n = Math.Min(1016, jpeg.Length - offset);
            var data = new byte[1024];
            data[0] = 2; data[1] = 7; data[2] = (byte)key; data[3] = (byte)(offset + n == jpeg.Length ? 1 : 0);
            data[4] = (byte)n; data[5] = (byte)(n >> 8); data[6] = (byte)part; data[7] = (byte)(part >> 8);
            Buffer.BlockCopy(jpeg, offset, data, 8, n);
            yield return data;
        }
    }
    public async Task Send(int key, byte[] jpeg, CancellationToken token)
    {
        foreach (var report in Reports(key, jpeg)) await write.WriteAsync(report.AsMemory(), token);
    }
    public async Task Listen(Action<int> press, CancellationToken token)
    {
        var buffer = new byte[512];
        var down = new bool[32];
        while (!token.IsCancellationRequested)
        {
            int n = await read.ReadAsync(buffer.AsMemory(), token);
            if (n == 0) throw new IOException("Device disconnected");
            if (n < 36 || buffer[0] != 1) continue;
            for (int i = 0; i < 32; i++)
            {
                bool next = buffer[4 + i] != 0;
                if (next && !down[i]) press(i);
                down[i] = next;
            }
        }
    }
    public void Dispose() { read.Dispose(); write.Dispose(); }
}

sealed class Device(Layout layout, Dashboard dashboard, Actions actions, string serial)
{
    readonly long[] highlight = new long[32];
    readonly RecoveryPolicy policy = new();
    volatile TaskCompletionSource restart = NewSignal();
    static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    public void RequestRestart() => restart.TrySetResult();

    void Press(int key, Tile?[] displayed)
    {
        var action = Volatile.Read(ref displayed[key])?.Action;
        if (action == null) return;
        Interlocked.Exchange(ref highlight[key], Environment.TickCount64 + 180);
        actions.Dispatch(action);
    }

    sealed class WriteFault(string message, Exception error) : IOException(message, error);

    public async Task Run(CancellationToken stop)
    {
        int consecutive = 0;
        bool persistent = false;
        while (!stop.IsCancellationRequested)
        {
            bool matched = false;
            var signal = restart;
            try
            {
                if (!signal.Task.IsCompleted)
                {
                    using var deck = HidDeck.Find(serial) ?? throw new IOException("Waiting for configured XL");
                    matched = true;
                    await Session(deck, signal.Task, stop);
                }
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                if (dashboard.Connected) { consecutive = 0; persistent = false; }
                consecutive++;
                if (consecutive <= 4 || consecutive % 12 == 0)
                    AppLog.Write($"USB attempt {consecutive}: {e.Message}");
                bool escalate = policy.RecordFault(Environment.TickCount64, matched, e is WriteFault);
                persistent |= escalate;
                dashboard.DeviceStatus = !matched ? "Waiting for the XL" :
                    persistent ? "USB still unresponsive · retrying" : "USB interrupted · reconnecting";
                if (!signal.Task.IsCompleted && !escalate)
                {
                    dashboard.Connected = false;
                    await Wait(signal.Task, consecutive < 4 ? 2500 : 5000, stop);
                    continue;
                }
            }
            finally { dashboard.Connected = false; }

            // Session has ended and both HID handles have been closed before PnP is called.
            stop.ThrowIfCancellationRequested();
            bool manual = signal.Task.IsCompleted;
            if (manual) restart = NewSignal();
            if (!policy.ReserveRestart(Environment.TickCount64, serial, Recovery.Present(serial), manual))
            {
                dashboard.DeviceStatus = "XL restart limited or device absent · retrying";
                if (manual || consecutive <= 4) AppLog.Write("XL restart skipped (absent, different serial, or cooldown).");
                await Wait(restart.Task, 5000, stop);
                continue;
            }
            dashboard.DeviceStatus = "Restarting XL in Windows";
            AppLog.Write($"Requesting Windows restart for the XL ({(manual ? "manual" : "repeated write failures")}).");
            try
            {
                await Recovery.Restart(serial, stop);
                AppLog.Write("Windows completed the XL restart. Waiting for a full frame.");
                dashboard.DeviceStatus = "Reconnecting XL";
                consecutive = 0;
                persistent = false;
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                dashboard.DeviceStatus = "Windows restart failed · retrying USB";
                AppLog.Write($"XL restart failed: {ex.Message} (0x{ex.HResult:X8})");
            }
            await Wait(restart.Task, 2000, stop);
        }
    }

    static async Task Wait(Task signal, int ms, CancellationToken stop)
    {
        await Task.WhenAny(signal, Task.Delay(ms, stop));
        stop.ThrowIfCancellationRequested();
    }

    async Task Session(HidDeck deck, Task manual, CancellationToken stop)
    {
        var displayed = new Tile?[32];
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var input = deck.Listen(key => { if (!session.IsCancellationRequested) Press(key, displayed); }, session.Token);
        var output = Refresh(deck, displayed, session.Token);
        try
        {
            var first = await Task.WhenAny(input, output, manual).WaitAsync(stop);
            if (first == manual) return;
            await first;
            throw new IOException("XL session ended.");
        }
        finally
        {
            // Bound teardown even when a driver does not complete a cancelled request promptly.
            var cancelling = session.CancelAsync();
            try { await Task.WhenAll(input, output, cancelling).WaitAsync(TimeSpan.FromSeconds(2)); }
            catch (TimeoutException) { AppLog.Write("USB cancellation exceeded two seconds. Closing the handles."); }
            catch (Exception) { /* The primary failure is handled by Run. */ }
        }
    }

    async Task Refresh(HidDeck deck, Tile?[] displayed, CancellationToken token)
    {
        bool[] wasPressed = new bool[32];
        bool first = true;
        int heartbeat = 0;
        using var clock = new FrameClock();
        string lastPage = "";
        long nextCheck = Environment.TickCount64 + 20000;
        while (!token.IsCancellationRequested)
        {
            long start = Stopwatch.GetTimestamp();
            long now = Environment.TickCount64;
            var name = layout.Current;
            bool fullPage = first || name != lastPage;
            lastPage = name;
            var page = dashboard.Page(name);
            // Keep a periodic write on static pages without a 32-image burst every 20 seconds.
            int probe = -1;
            if (now >= nextCheck) { probe = heartbeat++ % 32; nextCheck = now + 20000; }
            int count = 0;
            for (int i = 0; i < 32; i++)
            {
                token.ThrowIfCancellationRequested();
                bool pressed = Interlocked.Read(ref highlight[i]) > now;
                if (i != probe && page[i] == displayed[i] && pressed == wasPressed[i]) continue;
                var jpeg = Renderer.Encode(page[i], true, pressed);
                try
                {
                    // This deadline also expires if the driver ignores cancellation.
                    await deck.Send(i, jpeg, token).WaitAsync(TimeSpan.FromSeconds(2), token);
                }
                catch (Exception e) when (!token.IsCancellationRequested && e is TimeoutException or IOException or OperationCanceledException)
                {
                    throw new WriteFault($"XL key {i} ({page[i].Kind}) write failed, {count} keys sent this frame, " +
                        $"{Environment.TickCount64 - now} ms into frame: {e.GetType().Name} 0x{e.HResult:X8}", e);
                }
                token.ThrowIfCancellationRequested();
                Volatile.Write(ref displayed[i], page[i]);
                wasPressed[i] = pressed;
                count++;
                if (fullPage && count % 8 == 0 && i != 31) await Task.Delay(2, token);
            }
            if (first)
            {
                dashboard.DeviceStatus = "Deck connected";
                dashboard.Connected = true;
                AppLog.Write($"XL firmware {deck.Firmware}, first frame sent ({count} keys, {Environment.TickCount64 - now} ms)");
                first = false;
            }
            await clock.Pace(start, name == "live" && Spectrum.Active ? dashboard.Fps : 0, token);
        }
    }
}
