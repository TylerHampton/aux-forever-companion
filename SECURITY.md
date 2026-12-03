# Security Model & Threat Analysis

This document lists the concrete ways a World of Warcraft companion app could harm a player and the code-level controls in `auxForever Companion` that prevent them.

| Threat | Control in this repository | Where to verify |
|---|---|---|
| Uploading user files, tokens, or `WTF` / `SavedVariables` | `PriceFetcher` allows only HTTPS `GET` requests to `https://raw.githubusercontent.com/TylerHampton/aux-forever-companion/data/`, disables cookies, and blocks redirects. `LuaWriter` explicitly throws on any path containing `WTF` or `SavedVariables`. | `src/AuxForeverCompanion.Core/PriceFetcher.cs`, `src/AuxForeverCompanion.Core/LuaWriter.cs` |
| Injecting malicious WoW Lua code through price downloads | Downloaded files are parsed by `StrictJson`, which rejects strings, floats, negative prices, unsafe slugs, and item count mismatches. `LuaWriter` formats only validated integers into a fixed static table template. | `src/AuxForeverCompanion.Core/StrictJson.cs`, `src/AuxForeverCompanion.Core/LuaWriter.cs` |
| Background cryptomining or compute drain | Default **System Tray (Hourly)** mode sleeps on a 1-hour timer (0% CPU idle), installs nothing in Windows, and exits completely on **Quit**. Optional **Start minimized in tray with Windows** (`--minimized`, off by default, explicit confirmation + 1-click removal) adds only one user-level `HKCU\...\Run` entry visible in Windows Task Manager. **Manual Only** runs zero background process, and opt-in **Windows Task** (`--once`, explicit confirmation + 1-click removal) runs ~1 second/hour and exits (0% CPU, 0 MB RAM). | `src/AuxForeverCompanion.App/MainWindow.xaml.cs`, `src/AuxForeverCompanion.Core/StartupHelper.cs`, `src/AuxForeverCompanion.Core/TaskSchedulerHelper.cs` |
| Silent bait-and-switch updates | No auto-updater code exists in the app. Every release is compiled cleanly by GitHub Actions from public source. | `.github/workflows/build-and-test.yml`, `.github/workflows/release.yml` |
| Privilege escalation / Admin access | `app.manifest` sets `requestedExecutionLevel level="asInvoker"`. Optional Startup writes strictly to `HKCU` (current user) and Task Scheduler runs under the current user without `/RL HIGHEST`. | `src/AuxForeverCompanion.App/app.manifest`, `src/AuxForeverCompanion.Core/StartupHelper.cs`, `src/AuxForeverCompanion.Core/TaskSchedulerHelper.cs` |
| Blizzard anti-cheat (Warden) violations | The app never inspects running processes, never reads WoW memory, never modifies game executables, and never sends input. | Entire `src/` tree |

## Reporting a security issue

Please open a private security advisory on GitHub or report it via the repository Issues tab with reproduction steps.
