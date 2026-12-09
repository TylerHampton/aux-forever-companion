# auxForever Companion

A tiny, open-source, download-only Windows companion app that keeps your [auxForever](https://github.com/TylerHampton/aux-forever) auction house prices updated every hour using Blizzard's WoW: Forever Auction House API.

aux by shirsig, re-imagined by a fan.

## Why this app is built this way

You should not have to take any developer's word that a desktop app is safe. This repository is kept intentionally small, dependency-free, and easy to read from top to bottom:

- **No uploads, no login, no telemetry:** The app only issues HTTPS `GET` requests to the public `data` branch of this repository (`raw.githubusercontent.com`). Cookies and HTTP redirects are disabled in code.
- **No Lua code downloaded:** The app downloads strictly plain integer JSON data, rejects any non-integer field or unsafe market slug, and writes a static data-only `prices.lua` table locally.
- **Never touches `WTF` or `SavedVariables`:** The app refuses any path inside `WTF` or `SavedVariables`. It writes only `Interface\AddOns\auxForever_AppData\prices.lua` and `auxForever_AppData.toc`.
- **Installs nothing in Windows by default:** By default, **System Tray (Hourly)** keeps the app visible in your Windows system tray, checks once per hour (~0% CPU idle), and exits completely when you click **Quit**. You can optionally enable **Start minimized in tray with Windows** (off by default; shows the exact `HKCU\...\Run` entry before adding it, visible in Task Manager > Startup apps, and removable in one click), switch to **Manual Only** (zero background process), or explicitly opt into **Windows Task** (which tells you the exact user-level task name `auxForeverCompanion_Hourly` it creates and how to remove it in one click or in Windows Task Scheduler).
- **No silent auto-updater:** The app never downloads or runs new executables.
- **Tiny native binary (~102 KB):** Built on the `.NET Framework 4.8` already included in Windows 10 and 11, with zero external NuGet packages and zero bundled Chromium/Electron browser processes.
- **Automated GitHub Actions builds:** Every `.exe` is compiled directly on GitHub's runners from this public repository with a published SHA-256 checksum.

## How to verify it yourself

Do not trust any app's own claims. Use Windows' built-in tools:

1. **Check the executable hash and GitHub build attestation:** Run `Get-FileHash -LiteralPath '.\auxForeverCompanion.exe' -Algorithm SHA256` in PowerShell and compare it against `SHA256SUMS.txt` on the GitHub Releases page (or look it up on VirusTotal). You can also verify the cryptographic Sigstore build provenance with `gh attestation verify auxForeverCompanion.exe -R TylerHampton/aux-forever-companion`.
2. **Watch real network, CPU, and disk activity:** Click **Open Windows Resource Monitor** in the app (or run `perfmon.exe /res`), select `auxForeverCompanion.exe`, and inspect the **Network**, **CPU**, and **Disk** tabs directly.
3. **Inspect what left your PC and what was written:** Click **Inspect last request** to view the outbound HTTP `GET` header summary, and **Open prices.lua** to read the generated Lua table in Notepad.

## Don't want to run any `.exe`? Use the plain-text PowerShell script

If you prefer not to run any compiled binary, [`scripts/update-prices.ps1`](scripts/update-prices.ps1) performs the exact same download, integer validation, and `prices.lua` write in plain text you can read in Notepad:

```powershell
.\scripts\update-prices.ps1 -Region us -Market normal-alliance
```

## Code signing policy

Every release binary is compiled automatically on GitHub Actions from this public repository with cryptographic GitHub Build Provenance Attestations (Sigstore), a published SHA-256 checksum, and a VirusTotal link. Authenticode Windows code signing is not enabled yet (SignPath Foundation's free open-source program requires broader public visibility before issuing a certificate, so we plan to reapply as the project grows). If you prefer not to click past Windows SmartScreen on an unsigned executable, use the plain-text PowerShell script above.

- **Committers, reviewers, and approvers:** Repository owner [`@TylerHampton`](https://github.com/TylerHampton) (protected with multi-factor authentication).
- **Privacy policy:** This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. When the user triggers or enables price updates, the app performs read-only HTTPS `GET` requests to GitHub (`raw.githubusercontent.com`, governed by the [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement)) to download public auction house price snapshots. No cookies, telemetry, account identifiers, or local files are ever uploaded.

## Setup (maintainers: enabling the hourly Blizzard publisher)

The hourly GitHub Action (`.github/workflows/publish-prices.yml`) fetches WoW: Forever Auction House snapshots across **US, EU, KR, and TW** (all active rulesets and Alliance, Horde, and neutral Blackwater houses) and publishes compact numeric JSON files to the orphan `data` branch.

1. Create a free Battle.net API client at `https://develop.battle.net/access/clients`.
2. In this GitHub repository, open **Settings > Secrets and variables > Actions** and add:
   - `BLIZZARD_CLIENT_ID`
   - `BLIZZARD_CLIENT_SECRET`
3. Open the **Actions** tab, select **Publish Hourly Prices**, and click **Run workflow** to generate the first snapshot immediately. After that, it runs automatically every hour.

## Building and testing locally

```bash
# Python hourly publisher tests (stdlib only, no pip install needed)
python3 -m unittest discover -s publisher -v

# C# core security and unit tests (.NET 8 SDK, runs on Linux or Windows)
dotnet run --project src/AuxForeverCompanion.Tests

# Windows single-file executable (Windows with .NET SDK)
dotnet build src/AuxForeverCompanion.App/AuxForeverCompanion.App.csproj -c Release -o out
```

## License

MIT. See [LICENSE](LICENSE).
