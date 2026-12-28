# Deck Dashboard for Windows

Launch **Deck Dashboard** from the desktop or open `app\DeckDashboard.exe`. The app starts in the notification area. Double-click its icon or run the shortcut again to open [the editor](http://localhost:8765/). Right-click the icon to return to Live, open the data folder, or exit. This installation starts manually.

The standalone Windows x64 executable contains its runtime, C# workers, default buttons, icon and browser UI. Avoid running two controllers for the same XL.

## Data and configuration

The tray menu opens `%LOCALAPPDATA%\DeckDashboard`.

| File | Purpose |
| --- | --- |
| `config.json` | XL serial number, localhost port and spectrum frames per second (0 disables the spectrum). Restart after editing. |
| `pages.json` | Created on the first edit. Stores the editable pages. Live is generated dynamically. |
| `pages.json.bak` | Previous saved layout. Exit before restoring it. |
| `deck.log` | Startup, USB and integration diagnostics. Rotates to `deck.log.old`. |

The built-in Tools, Mendix, Apps and Prompts layouts come from `src/Assets/pages.json`. Key positions use zero-based column and row. The existing 18 command names map directly to C# handlers. Adding a new built-in command requires updating the handlers and `commands.json`. Use **Start a program** in the editor to run an external application. The editor can launch programs as your Windows user, so keep it local.

## Live dashboard

The temperature key checks the Windows CPU thermal zone and NVIDIA GPU every five seconds. The CPU bar turns yellow at 85°C and the GPU bar at 80°C. Each turns red after 30 continuous seconds at or above 95°C for CPU or 85°C for GPU. A sample at 100°C CPU or 87°C GPU turns that bar red immediately. A cooler reading below the sustained threshold, a missing reading or a sampling gap longer than ten seconds resets that sensor's timer. These colors are display alerts only.

The CPU / RAM key samples CPU once a second. It shows Windows **% Processor Utility** for all processors, capped at 100%. Select the key in the editor to see the uncapped utility alongside **CPU busy time**. Utility reflects processor speed, so it can exceed 100% during boost. Busy time measures the share of time processors spent working. If the utility counter is unavailable, the key uses busy time and retries the counter every minute. Dashes mean there is no valid reading yet.

Session keys have a blue CODEX or orange CLAUDE header. The center shows the project, with word breaks and a trailing `-main` omitted for readability. The bottom band shows time in the current state and context usage. Amber ▶ means working, green ✓ means ready, coral Ⅱ means waiting or another attention state, and coral ■ means stopped. The band pulses briefly after a turn ends.

Select a Codex key to open the corresponding [local thread](https://learn.chatgpt.com/docs/app/commands). Codex activity comes from local rollout events under `CODEX_HOME\sessions` or `%USERPROFILE%\.codex\sessions`. The Codex monitor keeps completed and stopped turns visible for 10 minutes and drops a working turn after 30 minutes without activity. This is a recent activity view and can differ from the tabs open on screen.

### Questions and approvals

Sessions needing attention sort first and show a coral pause band. With up to eight sessions, the key underneath identifies a Question, Approval or other Input request. AGENTS shows the number waiting while any prompts are pending. Press the session key to open the conversation and respond there.

The dashboard tracks Codex question calls, matching replies, explicit permission requests, Claude AskUserQuestion and ExitPlanMode, and session status. A final response ending in a question mark is also treated as a question. This is a heuristic and can include optional follow-ups. Long-running commands alone do not count. A matching reply, tool result, new turn or cancellation clears the corresponding indicator. Some approvals can remain highlighted while an approved command runs, until its result arrives. The usual session expiry limits still apply.

For permission dialogs, the user hooks invoke the installed EXE with `--prompt-hook codex` or `--prompt-hook claude`. The handler consumes JSON on stdin, writes no decision or output, and exits without starting another controller. Only a provider, session ID, event category and file timestamp are used in the local `prompts` folder. Hook signals expire after 12 hours. Codex requires review of the new PermissionRequest command in `/hooks` before it runs. Claude also uses question and plan tool events, permission notifications, and MCP elicitation events. Restart existing clients if needed to reload hooks.

To remove the integration, remove only groups containing `DeckDashboard.exe --prompt-hook` from `~/.codex/hooks.json` and `~/.claude/settings.json`. If moving the EXE, update both command paths and review the changed Codex hook. Session-file detection runs independently.

Codex subagents have a purple header with a branch symbol and the agent's name. The parent project stays visible even in the compact layout. When parent metadata is unavailable, the agent's own working folder provides the project name. Select the key in the web editor to see the full project and assigned task when recorded. Pressing the physical key opens the subagent's thread.

Press **OUTPUT** (row 3, column 1) to cycle daily usage through Both, Claude and Codex. The label below the total identifies the selected view. OUTPUT counts generated tokens, CALLS counts Claude requests and distinct Codex usage updates, and CACHE shows the share of input served from cache. The four hourly charts use orange for Claude and blue for Codex. A white tick marks the current hour. AGENTS includes both providers and subagents. Its web details show the breakdown. Local totals depend on the available session files and can differ from provider billing.

The equalizer targets the configured frame rate as soon as the first frame is delivered. The browser preview draws the spectrum separately from the once-per-second page updates.

## Integrations

- Live reads Claude session metadata and transcript usage from the current user's `.claude` folder. Clipboard AI sends the selected clipboard text to the signed-in Claude CLI and puts its response on the clipboard. It uses Sonnet with tools disabled.
- Classic Outlook provides the calendar through COM. Join Next selects a Teams meeting in progress or starting within 20 minutes. Notes go to Documents\Meeting Notes.
- Monitor controls use `D:\DevTools\controlmymonitor\ControlMyMonitor.exe` with the two existing Dell display IDs. Application paths are defined in the embedded pages and action handlers.
- Free Ports stops Java or Javaw listeners on 8080 and 8090. It cannot distinguish a Mendix runtime from a different Java application on those ports.
- The spectrum samples Windows playback through WASAPI. Temperature tiles use Windows thermal counters and NVIDIA NVML. Unsupported readings show dashes.

## Diagnostics

A connected status means the XL matched the configured serial and all 32 initial key images were sent. The app sends changes in small batches. Every 20 seconds it refreshes a single rotating key on static pages. It sends a fresh full frame on connection. The log records the key, tile type, timing and exception for failed writes.

### Automatic USB recovery

Each image has a two-second write deadline. After a write fault the worker closes the HID session and retries. Three write faults on the matched XL within 90 seconds qualify for a Windows device restart. The worker closes its handles and checks the specific device is present before requesting the task. Missing hardware, ordinary read disconnects and rendering errors do not count as write faults. Automatic requests are limited to one every five minutes and two per rolling hour while the app is running. The editor and telemetry continue during recovery.

To request a restart manually, right-click the tray icon and choose **Restart XL USB connection**. Manual requests have a 30-second cooldown. Check the log for a successful Windows restart followed by a fresh 32-key frame. A successful Windows command alone does not establish that the panel is responsive.

The on-demand Task Scheduler entry `Deck Dashboard - Restart XL YOUR_XL_SERIAL` has no triggers. It runs only Windows [PnPUtil](https://learn.microsoft.com/en-us/windows-hardware/drivers/devtest/pnputil-command-syntax) with the argument `/restart-device "USB\VID_0FD9&PID_006C\YOUR_XL_SERIAL"`. The dashboard user can read and run it. Only administrators and SYSTEM can edit it. The dashboard runs at normal user privileges and starts manually. The task cannot restart the hubs or the other deck. To remove the task, delete that single entry in Task Scheduler as administrator. Normal HID reconnects will continue.

The one-time installer in `setup` requests Windows administrator approval to register the task. Run it from the intended dashboard user's session if the task is missing. It never overwrites an existing task. Rebuild it from the `csharp` directory with the Windows .NET Framework compiler using `%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe /nologo /target:winexe /platform:x64 /win32icon:src\Assets\DeckDashboard.ico /out:setup\XLRecoverySetup.exe setup\RecoverySetup.cs src\RecoveryTarget.cs` in Command Prompt.

A Windows device restart can recover a stalled connection, but it cannot guarantee that an upstream hub cuts power. If issues persist, [Elgato recommends a direct USB connection](https://help.elgato.com/hc/en-us/articles/18176013425165-Elgato-Stream-Deck-XL-Quick-Start-Guide).

| Command from the app folder | Effect |
| --- | --- |
| `DeckDashboard.exe --open` | Open the running editor |
| `DeckDashboard.exe --stop` | Exit the running C# dashboard |
| `DeckDashboard.exe --restart-xl` | Ask the running dashboard to restart the specific XL through the installed task |
| `DeckDashboard.exe --preview previews` | Render all pages using local data and a synthetic spectrum without opening USB |
| `DeckDashboard.exe --self-test checks` | Generate synthetic previews and a test report without sending button actions |
| `DeckDashboard.exe --simulate` | Start a separate editor at http://localhost:8766 with isolated edits, no USB and no desktop actions |
| `DeckDashboard.exe --simulate --stop` | Stop the simulation |

## Build

Use a .NET 10 SDK on Windows. From this directory run `dotnet publish src/DeckDashboard.csproj -c Release -o app` with the application closed. Only the EXE in `app` is needed at runtime.

The hardware worker is in `Device.cs`, restart policy and task client in `Recovery.cs`, fixed device identity in `RecoveryTarget.cs`, data providers in `Telemetry.cs` and `Native.cs`, layouts and drawing in `Dashboard.cs`, `Layout.cs` and `Renderer.cs`, desktop actions in `Actions.cs` and `WindowsTools.cs`, and the local Kestrel API in `Editor.cs`.
