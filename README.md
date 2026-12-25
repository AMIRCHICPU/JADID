# Parvaz Download Manager · مدیریت دانلود پرواز

A fast, resumable download manager for Windows 11 with a modern dark Fluent UI, switchable accent colors,
a full Persian (RTL) and English interface, and video downloads through yt-dlp.

## Features

**Engine**
- Multi-connection downloads with HTTP Range (1–16 connections per file)
- Dynamic splitting: a connection that finishes helps the segment with the most bytes left
- Automatic single-connection mode (with a notice) when the server has no Range support
- Pause and resume, also after closing the app or restarting Windows (progress is checkpointed every 2 s: snapshot → flush to disk → SQLite)
- Resume is refused if the file changed on the server (size, ETag, Last-Modified, and `If-Range` on every request)
- Automatic retry with back-off when the connection drops; stalled connections are reconnected after 30 s
- Replace an expired link and keep every byte already downloaded
- Free-space check, Windows-safe file names, `name (1).ext` for duplicates
- Optional MD5 / SHA-256 verification

**Managing downloads**
- Queue with concurrent-download limit, priorities and reordering
- Automatic categories (Video, Music, Documents, Programs, Compressed, Other), each with its own folder
- Search, filters, sorting
- Add many links at once, drag & drop links or `.txt`/`.url` files, clipboard link detection (can be turned off)

**Video**
- Paste a page link: title, thumbnail, duration and every quality with its approximate size
- Audio only (MP3 / M4A), subtitles, playlists with per-video selection
- Audio and video are merged automatically (FFmpeg); YouTube support uses Deno as yt-dlp's JavaScript runtime
- "Update yt-dlp" button in Settings; DRM-protected content shows a clear "not supported" message

**Interface**
- Fluent design with Mica, rounded corners and short animations
- Sidebar of categories, list in the middle, collapsible details panel with per-segment progress and a live speed chart
- Tray icon next to the Windows clock, notifications when a download finishes or fails
- Designed empty, loading and error states
- Dark by default; purple, blue, emerald, orange, red, pink presets or any custom color; applied instantly
- Persian and English, switched instantly; full right-to-left layout with the bundled Vazirmatn font; links, paths and file names stay left-to-right
- All texts live in `src/ParvazDM.Presentation/Strings/fa.json` and `en.json`

**Privacy and safety**
- No telemetry; nothing about you is sent anywhere
- Downloaded files are never opened or run automatically
- Proxy password stored in Windows Credential Manager

## Project layout

| Project | What it is |
|---|---|
| `src/ParvazDM.Core` | Engine, queue, SQLite storage, yt-dlp integration (cross-platform `net10.0`) |
| `src/ParvazDM.Presentation` | View models (CommunityToolkit.Mvvm), localization, theme tokens (cross-platform `net10.0`) |
| `src/ParvazDM.App` | WinUI 3 app (Windows App SDK 2.7, unpackaged, self-contained) |
| `tests/ParvazDM.Core.Tests` | xUnit tests, including end-to-end tests against a local HTTP server |
| `installer/ParvazDM.iss` | Inno Setup script (per-user install, no admin rights needed) |
| `build/build-installer.ps1` | One command: test → publish → bundle yt-dlp/FFmpeg/Deno → installer |

## Build

Requirements: Windows 10 2004+ / Windows 11, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).
Inno Setup 6 is installed automatically by the script if it is missing.

```powershell
# Installer (x64):
powershell -ExecutionPolicy Bypass -File build\build-installer.ps1
# → artifacts\installer\ParvazDM-Setup-1.0.0-x64.exe

# ARM64:
powershell -ExecutionPolicy Bypass -File build\build-installer.ps1 -Arch arm64

# Tests only (also run on Linux/macOS):
dotnet test tests\ParvazDM.Core.Tests

# Run from source:
dotnet run --project src\ParvazDM.App -p:Platform=x64
```

Every push to `main` also builds the installer on GitHub Actions (`.github/workflows/build.yml`).

## Where data is kept

- Downloads list and settings: `%LOCALAPPDATA%\ParvazDM\parvaz.db`
- Crash log (only if something fails): `%LOCALAPPDATA%\ParvazDM\crash.log`
- Bundled tools: `<install folder>\tools` (yt-dlp updates itself there)

## Licenses

Vazirmatn font: SIL Open Font License (`Assets/Fonts/Vazirmatn-OFL.txt`). FFmpeg is bundled as the LGPL build,
yt-dlp under the Unlicense, Deno under MIT.
