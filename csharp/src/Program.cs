static class AppLog
{
    public static string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeckDashboard");
    static readonly object gate = new();
    public static void Write(string message)
    {
        lock (gate)
        {
            try
            {
                var file = Path.Combine(Folder, "deck.log");
                if (File.Exists(file) && new FileInfo(file).Length > 4_000_000) File.Move(file, file + ".old", true);
                File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}\r\n");
            }
            catch (IOException) { }
        }
    }
}
record Settings(string Serial = "YOUR_XL_SERIAL", int Port = 8765, int MuralFps = 20);

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["--prompt-hook", var provider])
        {
            try { PromptSignals.Receive(provider, Console.OpenStandardInput(), AppLog.Folder); }
            catch (Exception) { } // Hooks must fail open and never echo input or block a tool.
            return 0;
        }
        bool simulate = args.Contains("--simulate");
        if (simulate) AppLog.Folder = Path.Combine(AppLog.Folder, "simulation");
        Directory.CreateDirectory(AppLog.Folder);
        try
        {
            if (args.Length == 2 && args[0] == "--self-test") { Checks.Run(args[1]); return 0; }
            string path = Path.Combine(AppLog.Folder, "config.json");
            if (!File.Exists(path)) File.WriteAllText(path, JsonSerializer.Serialize(new Settings(Port: simulate ? 8766 : 8765), Layout.Json));
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path), Layout.Json)!;
            if (settings.MuralFps is < 0 or > 60 || settings.Port is < 1 or > 65535 || string.IsNullOrWhiteSpace(settings.Serial))
                throw new ArgumentException("Check config.json for serial, port and frame rate (0–60).");
            string url = $"http://localhost:{settings.Port}/";
            string suffix = simulate ? "-Simulation" : "";
            using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeckDashboard-Quit" + suffix);
            if (args.Contains("--stop")) { quit.Set(); return 0; }
            const string restartEvent = @"Local\DeckDashboard-RestartXL";
            if (args.Contains("--restart-xl"))
            {
                if (simulate || !EventWaitHandle.TryOpenExisting(restartEvent, out var request)) return 2;
                using (request) request.Set();
                return 0;
            }
            if (args.Contains("--open")) { WindowsTools.Launch(url); return 0; }
            var layout = new Layout(AppLog.Folder);
            var dashboard = new Dashboard(layout, url, settings.MuralFps);
            if (simulate) dashboard.DeviceStatus = "Simulation · desktop actions disabled";
            var telemetry = new Telemetry(dashboard);
            if (args.Length == 2 && args[0] == "--preview")
            {
                if (!simulate)
                {
                    using var cpu = new CpuMonitor();
                    cpu.Read();
                    var interval = Task.Delay(1000);
                    foreach (Action sample in new Action[]{telemetry.Sessions,telemetry.CodexData,telemetry.UsageTotals,telemetry.SystemStats,telemetry.Temperatures,
                        ()=>dashboard.MicStatus=Mic.State(),()=>telemetry.CalendarUpdate().Wait(TimeSpan.FromSeconds(10))})
                        try { sample(); } catch (Exception e) { AppLog.Write("Preview: " + e.Message); }
                    interval.Wait();
                    dashboard.Cpu = cpu.Read();
                }
                Directory.CreateDirectory(args[1]);
                foreach (var name in layout.Snapshot.Keys.Prepend("live"))
                    Renderer.Preview(dashboard.Page(name, preview: true), Path.Combine(args[1], $"live-{name}.png"));
                return 0;
            }
            using var mutex = new Mutex(true, @"Local\StreamDeckXL-Live" + suffix, out var first);
            if (!first) { WindowsTools.Launch(url); return 0; }
            ApplicationConfiguration.Initialize();
            using var ui = new Control();
            _ = ui.Handle;
            using var icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!)!;
            using var menu = new ContextMenuStrip();
            using var tray = new NotifyIcon { Text = simulate ? "Deck Dashboard (simulation)" : "Deck Dashboard", Icon = icon, ContextMenuStrip = menu, Visible = true };
            void Notify(string title, string message)
            {
                if (!ui.IsDisposed) ui.BeginInvoke(() => tray.ShowBalloonTip(4000, title, message, ToolTipIcon.Info));
            }
            var actions = new Actions(layout, dashboard, ui, Notify, simulate);
            var worker = new Device(layout, dashboard, actions, settings.Serial);
            using var restart = !simulate && settings.Serial == RecoveryTarget.Serial ?
                new EventWaitHandle(false, EventResetMode.AutoReset, restartEvent) : null;
            menu.Items.Add("Open dashboard", null, (_, _) => WindowsTools.Launch(url));
            tray.DoubleClick += (_, _) => WindowsTools.Launch(url);
            menu.Items.Add("Show live page", null, (_, _) => layout.Show("live"));
            if (restart != null) menu.Items.Add("Restart XL USB connection", null, (_, _) => worker.RequestRestart());
            menu.Items.Add("Open data folder", null, (_, _) => WindowsTools.Launch(AppLog.Folder));
            menu.Items.Add("Exit", null, (_, _) => Application.ExitThread());
            using var stop = new CancellationTokenSource();
            using var timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (_, _) =>
            {
                if (quit.WaitOne(0)) Application.ExitThread();
                else if (restart?.WaitOne(0) == true) worker.RequestRestart();
            };
            timer.Start();
            var editor = Editor.Create(settings.Port, layout, dashboard, actions);
            Task.Run(() => editor.StartAsync()).GetAwaiter().GetResult();
            AppLog.Write($"Started {Environment.ProcessId} at {url} (simulation={simulate})");
            Task device = Task.CompletedTask;
            if (!simulate)
            {
                telemetry.Start(stop.Token);
                device = Task.Run(() => worker.Run(stop.Token));
            }
            try { Application.Run(); }
            finally
            {
                tray.Visible = false;
                stop.Cancel();
                try { device.Wait(2500); } catch (AggregateException) { }
                Task.Run(async () => { await editor.StopAsync(); await editor.DisposeAsync(); }).Wait(3000);
                AppLog.Write("Stopped");
            }
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Write(ex.ToString());
            if (args.Length == 0) MessageBox.Show(ex.Message, "Deck Dashboard", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }
}
