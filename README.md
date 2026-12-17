# AgentDeckXL

Track Codex and Claude sessions on an Elgato Stream Deck XL. See which agents are working, spot questions and approval requests, and press a session key to return to the conversation. The Windows tray app also shows daily usage, system readings, meetings and an audio spectrum.

![Dashboard with three simulated sessions and an audio spectrum](docs/dashboard.png)

## Try it without hardware

On Windows x64 with the .NET 10 SDK, run these commands from the repository root.

```text
dotnet publish csharp/src/DeckDashboard.csproj -c Release -o csharp/app
.\csharp\app\DeckDashboard.exe --simulate
```

Open the [simulation editor](http://localhost:8766/). Simulation keeps edits separate and disables USB and desktop actions. Run the executable with `--simulate --stop` to exit.

## Connect an XL

1. Disable control of the XL in the Elgato app before running a second controller.
2. Launch `csharp\app\DeckDashboard.exe` once to create the configuration, then exit from the tray menu.
3. Set `Serial` in `%LOCALAPPDATA%\DeckDashboard\config.json` to your XL serial number. Restart the app and open the [local editor](http://localhost:8765/).

Keep the editor local. It can launch programs as your Windows user. Review the default desktop actions, monitor IDs and application paths before using them. Session monitoring reads local activity files. Clipboard AI sends clipboard text to Claude when invoked.

Optional USB recovery requires a matching device ID. Replace `YOUR_XL_SERIAL` in `csharp/src/RecoveryTarget.cs` locally and rebuild both the dashboard and setup tool before installing the recovery task. Keep your serial out of commits.

See the [dashboard guide](csharp/README.md) for integrations, recovery and diagnostics. The executable name remains `DeckDashboard.exe`.
