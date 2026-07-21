# Codex Limits for Windows

A Windows system-tray adaptation of [thrr87/codex-limits](https://github.com/thrr87/codex-limits). It displays the remaining Codex allowance, reset time, pacing recommendation, and additional model/window limits.

This is an independent, unofficial project and is not affiliated with or endorsed by OpenAI.

![Codex Limits analytics dashboard](assets/codex-limits-screenshot.png)

## Requirements

- Windows 10 or 11
- The standalone Codex CLI installed, signed in, and available as `codex.exe` on `PATH` (the common `%APPDATA%\npm\codex.cmd` location is also detected)
- .NET 6 Desktop Runtime, unless you make a self-contained build

## Build and run

```powershell
.\build.ps1
.\bin\Release\net6.0-windows\Codex Limits.exe
```

For a portable, self-contained x64 executable:

```powershell
.\build.ps1 -Portable
```

The result is under `bin\Release\net6.0-windows\win-x64\publish`.

## Install or update in place

Keep the project at `C:\codex-limits-windows`, then run:

```powershell
.\build.ps1 -Install
```

This always publishes the runnable app to `C:\codex-limits-windows\Codex Limits.exe`
and creates or updates its current-user Windows startup entry. Startup launches stay
in the notification area; launching the executable yourself opens the dashboard.

## Behavior and privacy

- Starts the user-managed Codex CLI with `codex app-server` and reads its local rate-limit interface.
- Refreshes at launch and every ten minutes; double-click the tray icon to open the dashboard.
- Stores only percentage/reset samples under `%LOCALAPPDATA%\Codex Limits\history`, retained in daily JSON files for forecasting.
- The Analytics view reads numeric metadata from local Codex session JSONL files: token counts, timestamps, model names, reasoning-effort settings, context size, and task timing. It does not retain prompt or response text.
- Analytics provides 7/30/90-day token charts, model and reasoning-effort breakdowns, cache efficiency, session habits, and API-equivalent cost estimates.
- Parsed metadata is cached under `%LOCALAPPDATA%\Codex Limits\analytics-cache.json`; unchanged session files are not reparsed.
- Cost figures use public per-model API token prices and show both cached-token cost and an uncached equivalent. Cache writes are priced when reported. Estimates exclude tool-call fees and do not represent the price or value of a Codex subscription allowance.
- Has no telemetry or direct network client. The Codex CLI may contact the Codex service normally.

## Attribution

The architecture, app-server protocol flow, usage models, and forecasting approach are adapted from `thrr87/codex-limits`, Copyright (c) 2026 Thomas Ricouard, under the MIT License. See [LICENSE](LICENSE).
