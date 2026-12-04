# Quota Desk

A lightweight, native Windows app for tracking remaining AI coding quotas across **Codex**, **Cursor / Grok**, **Antigravity**, and **Claude** in one place.

> **Disclaimer:** Quota Desk is an unofficial Windows application. It is not affiliated with or endorsed by OpenAI, Cursor, xAI, Google, or Anthropic.

![Quota Desk with sample accounts](docs/quota-desk.png)

*Accounts shown above are sample data.*

## Features

- **Best-available ranking** — Automatically highlights the best account to use right now based on remaining quota and reset windows.
- **One-click switching** — Switch active local CLI sessions (with automatic pre-switch auth backups) or launch isolated Cursor profiles per account.
- **Flexible views & controls** — Switch between table and grid views, sort accounts, toggle remaining vs. used percentages, configure auto-refresh, and choose Dark, Light, or System themes.
- **Privacy mode** — Hide account email addresses with one click (enabled by default) for screenshots and screen sharing.
- **Built-in CLI helpers** — Detects installed provider CLIs, supports custom binary paths, and can run official CLI install scripts when needed.
- **Automatic updates** — Checks GitHub Releases for newer versions, downloads updates in the background, and prompts you to restart.

## Supported Providers

| Provider | What it tracks | Account & switching support |
| --- | --- | --- |
| **Codex** | 5-hour & weekly rate-limit windows, reset timers, and reset credits | Sign in or import active Codex CLI auth; one-click account switching |
| **Cursor / Grok** | Billing credit usage & product usage windows | Sign in or import Grok CLI auth; one-click Grok switching & per-account Cursor profile launch |
| **Antigravity** | Gemini & partner model quota windows and AI credits | Live sync via `agy` CLI or manual/pasted updates |
| **Claude** | Live Claude Code usage windows | Syncs active local Claude Code credentials (`.claude/.credentials.json`) |

## Download & Install

Grab the latest binaries from [GitHub Releases](https://github.com/makanafendi/quota-desk/releases/latest):

- **`Quota.Desk.Setup.exe`** — Per-user Windows installer (`%LOCALAPPDATA%\Programs\Quota Desk`). Does not require administrator privileges. Run it again at any time to **Repair** or **Remove**.
- **`Quota.Desk.exe`** — Portable single-file executable that runs without installing.

When a newer release is published, Quota Desk downloads it automatically and prompts you to restart to apply the update.

## Privacy & Credential Storage

- **Local-only:** Your accounts and usage data stay on your PC. Quota Desk only talks directly to the provider endpoints/CLIs you configure (plus GitHub Releases for update checks).
- **Encrypted vault:** Stored credentials are encrypted with **Windows DPAPI** (`DataProtectionScope.CurrentUser`) in `%APPDATA%\codex-usage\vault-native.json`, so only your Windows user account can decrypt them.
- **Safe switching:** Before replacing an active local auth file, Quota Desk saves a local backup under `%APPDATA%\codex-usage\`.

## Building from Source

### Requirements

- Windows (64-bit) with **.NET Framework 4.8** (pre-installed on Windows 10 and Windows 11)
- **Zero external build dependencies** — no .NET SDK, Visual Studio, or NuGet packages required; `build.ps1` compiles directly with Windows' built-in `csc.exe`.

### Build & Test

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
```

This compiles both `release\Quota Desk.exe` and `release\Quota Desk Setup.exe`, then runs the unit test suite. Pass `-SkipTests` to build without running tests:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1 -SkipTests
```
