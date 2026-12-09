# PsPad

A fast, native Windows PowerShell scratchpad and modern PowerShell ISE successor built with **.NET 10 WPF**, **WebView2 (offline Monaco Editor)**, and out-of-process PowerShell workers supporting both **PowerShell 7+ (`pwsh.exe`)** and **Windows PowerShell 5.1 (`powershell.exe`)**.

## Features

- **Zero-Friction Scratch Tabs**: Open PsPad and start typing multi-line PowerShell immediately. All scratch tabs silently auto-persist across restarts with zero save prompts, while still supporting **Open / Save As `.ps1`** and drag-and-drop.
- **PowerShell 7+ & Windows PowerShell 5.1**: Switch any tab between `pwsh.exe` and `powershell.exe`. Each tab runs an isolated out-of-process persistent session so variables, loaded modules, and `$PWD` survive across runs (`Reset Session` restarts cleanly anytime).
- **Live PowerShell IntelliSense**:
  - `TabExpansion2` completion for cmdlets, parameters, enum values, live session `$variables`, object `.Properties`/`.Methods()`, `[Type]::Members`, and paths.
  - Real-time AST syntax error squiggles plus optional **`PSScriptAnalyzer`** linting & formatting (with a built-in AST-aware fallback formatter).
  - Hover tooltips showing live variable types/values and command help, plus parameter signature hints.
- **ISE-Style Interactive Console**:
  - Streaming colorized output (Output, Host colors, Error, Warning, Verbose, Debug, Information, and ANSI SGR escape sequences) plus `Write-Progress` banner.
  - Interactive command prompt sharing the tab's live session, with per-tab command history (`Up`/`Down`) and live `Tab` completion.
  - Native WPF dialogs for `Read-Host`, `Read-Host -AsSecureString`, `Get-Credential`, `Prompt`, and `-Confirm` / `ShouldProcess` choices so interactive scripts never hang.
- **Code Snippets (`Ctrl+J` & Inline)**:
  - Built-in catalog of ~30 PowerShell snippets (functions, `[CmdletBinding()]`, `[Parameter()]`, validation attributes, loops, `try/catch`, `[PSCustomObject]`, splatting, classes, comment-based help) with interactive `$1`/`$2` tab-stops.
  - ISE-style `Ctrl+J` Snippets Picker supporting custom user snippets saved to `%LOCALAPPDATA%\PsPad\snippets.json`.
- **Explorers, Themes & Elevation**:
  - Collapsible **Variable Explorer** and **Command Explorer** sidebars.
  - **Dark**, **Light**, and **Classic ISE** (white script pane + `#012456` ISE blue console) themes.
  - Split layout switcher: Top/Bottom, Side-by-Side, Editor Only, Console Only.
  - `[ADMIN]` indicator badge and **Restart as Administrator** action.

## Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `F5` | Run entire script |
| `F8` | Run selection or current line |
| `Shift+F5` | Stop running script |
| `Ctrl+J` | Open Snippets picker |
| `Ctrl+L` | Clear console |
| `Shift+Alt+F` | Format script |
| `Ctrl+N` / `Ctrl+W` | New / Close tab |
| `Ctrl+O` / `Ctrl+S` | Open / Save `.ps1` |

## Prerequisites

- Windows 10 / 11 with Microsoft Edge WebView2 Runtime
- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- [Node.js](https://nodejs.org/) (used once to copy `monaco-editor` assets into `src/PsPad.App/Assets/Monaco`)
- PowerShell 7+ (`pwsh.exe`) and/or Windows PowerShell 5.1 (`powershell.exe`)

## Build & Run

1. Copy offline Monaco Editor assets:
   ```powershell
   Push-Location web
   npm install
   npm run copy-assets
   Pop-Location
   ```
2. Run from source:
   ```powershell
   dotnet run --project src/PsPad.App/PsPad.App.csproj
   ```
3. Run tests (executes unit tests and integration tests against both `pwsh.exe` and `powershell.exe`):
   ```powershell
   dotnet test PsPad.slnx -c Release
   ```

## Install Locally

Publish `PsPad.exe` and optionally add a Start Menu shortcut and `pspad` to your user `PATH`:

```powershell
.\scripts\install.ps1 -CreateShortcut -AddToPath
```

You can also pass a script path directly: `pspad .\my-script.ps1`.

## Releases & Branch Protection

- **Pre-built binaries**: Download `PsPad-vX.Y.Z-win-x64.zip` (framework-dependent) or `PsPad-vX.Y.Z-win-x64-self-contained.zip` from [GitHub Releases](https://github.com/johnstrand/powershell-pad/releases).
- **Workflow**: `main` is protected — all changes must go through a Pull Request with a passing `build-and-test` CI check.
- **Automatic incremental versioning**: Every merge to `main` runs tests, increments the patch version based on existing `v<Major>.<Minor>.*` tags (using `<VersionPrefix>` in `Directory.Build.props`), embeds the version in `PsPad.exe`, and publishes a new GitHub Release. Bump `<VersionPrefix>` in `Directory.Build.props` (e.g. `0.2.0`) via PR to start a new minor/major series.
