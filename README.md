# UFlow for Windows

Dictation for Windows that gets out of your way. Press **Right-Ctrl + Y**,
talk, press again — your words land where your cursor was. Everything runs
on-device. No server, no account, no subscription, no telemetry.

*"Too broke for Wispr Flow? Same."*

A pixel-faithful port of [UFlow for macOS](https://github.com/Wasik-Yousha/UFlow),
rebuilt on .NET 8 + Avalonia 11 with NVIDIA Parakeet TDT 0.6B v2 (int8 ONNX)
via sherpa-onnx. English-only. Works offline; the only network call this app
ever makes is the one-time first-run model download.

## Status

| Phase | Scope | State |
|---|---|---|
| 1 | Seamless core: tray agent · Right-Ctrl+Y · instant capture · Parakeet decode · paste-at-cursor | ✅ built, needs your Windows validation |
| 2 | Recorder HUD (REC lamp, live waveform, seven-segment counter) | 🚧 in progress |
| 3 | History + dictionary engine ported from TranscriptProcessor.swift | ⏳ |
| 4 | Boombox main window (from reference tokens/sounds/screenshots) | ⏳ |
| 5 | Inno Setup installer, autostart polish | ⏳ |

## Try it on Windows 10/11 x64

One file, that's the whole app: grab **`UFlow.exe`** (~51 MB) from this repo's
**Releases** page and double-click it. No installer, no .NET, nothing else.
Or build it yourself:

```powershell
git clone <this repo>
cd UFlow-Windows
scripts\build-windows.ps1        # restore + build + test + publish to handoff\app
handoff\app\UFlow.exe            # tray icon appears; no window opens
```

First run downloads the speech model (~661 MB) quietly inside the app — no
browser, resumable. Then: Right-Ctrl + Y anywhere, talk, Right-Ctrl + Y again.

Full acceptance checklist for a test session:
[docs/TESTING-CHECKLIST.md](docs/TESTING-CHECKLIST.md)

Diagnostics without dictating:

```
UFlow.exe --self-check     # pure-logic battery (+ native/mic/model checks on Windows)
```

Logs (events only, never dictated words): `%LOCALAPPDATA%\UFlow\logs\uflow.log`

## Privacy

- The microphone is used **only while recording**.
- Audio and transcripts never leave the machine. Ever. There is nothing to
  send them to.
- Transcripts are not stored in Phase 1–2; storage arrives with history in
  Phase 3 as local JSON you control.
- Logs record events and error codes, never words.

## Layout

```
src/UFlow.Core/       pure logic: chord state machine, model manifest,
                      paths, event-only logging, self-check battery
src/UFlow/            Windows shell: WH_KEYBOARD_LL hook, WASAPI capture,
                      Parakeet engine, first-run downloader, clipboard
                      paste-injection, session controller, tray, HUD
tests/UFlow.Tests/    cross-platform unit tests (pure logic)
tools/                API-surface inspection helpers used during development
scripts/              env bootstrap (build machine), Windows build script
reference/macos/      the original's Swift sources we port behavior from
docs/                 testing checklist & notes
```

## The contract

Everything is built against `WINDOWS-UFLOW-BUILD-PROMPT.md` in this repo —
the behavioral contract, locked technology choices, phase order, and the
definition of done. Read it before changing semantics.
