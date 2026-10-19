# UFlow for Windows — testing checklist (Phase 1 core + Phase 2 HUD)

Tray-only dictation agent: press **Right-Ctrl + Y**, talk, press again — your
words land where your cursor was. Everything runs on-device. No account, no
subscription, no telemetry.

Covers **Phases 1–2** from `WINDOWS-UFLOW-BUILD-PROMPT.md`. Still to come:
history/dictionary UI (Phase 3), boombox skin (Phase 4), installer (Phase 5).

---

## What's inside

```
app/            The entire program. Copy this folder anywhere and run UFlow.exe.
```

Built as a self-contained win-x64 binary — **no .NET install needed** on the
Windows machine. Includes the sherpa-onnx speech runtime
(`sherpa-onnx-c-api.dll`, `onnxruntime.dll`).

## First run

1. Copy `app/` to the Windows 10/11 x64 machine (anywhere;
   `%LOCALAPPDATA%\Programs\UFlow` is where the installer will put it later).
2. Run `UFlow.exe`. A mic glyph appears in the system tray. No window opens.
3. **First run downloads the speech model (~661 MB)** directly inside the app
   — no browser opens, no popups. Watch the tray tooltip:
   `UFlow — downloading speech model… NN%`. It resumes automatically if
   interrupted. Files land in `%LOCALAPPDATA%\UFlow\models\parakeet-v2\`.
4. When the tooltip says recording state instead, open Notepad, press
   **Right-Ctrl + Y**, say something, press it again. Your words appear.

Subsequent launches skip the download entirely. After the model is downloaded,
the app makes **zero network calls**, ever.

## Acceptance checklist (contract §6, Phases 1–2)

Test these on the Windows machine:

- [ ] Cold start: tray icon appears, no window in Alt-Tab.
- [ ] Dictate into Notepad → text lands at cursor.
- [ ] Dictate into Chrome address bar / VS Code / Word / Slack → lands each time.
- [ ] Clipboard before dictation == clipboard after (restore works).
- [ ] Plain `Y` typing unaffected everywhere; plain Right-Ctrl unaffected
      (test e.g. Ctrl+RightCtrl+Arrow combos if you use them).
- [ ] Empty tap-tap (press twice quickly without speaking) → nothing happens,
      clipboard untouched.
- [ ] Rapid double-tap cannot wedge the agent (a third press works normally).
- [ ] Foreground changes mid-dictation (start in Notepad, click into Chrome,
      stop): transcript still pastes AND remains on the clipboard (safety net).
- [ ] Elevated target (run an admin Command Prompt, dictate into it):
      nothing pastes, nothing crashes, clipboard untouched.
- [ ] Second launch of UFlow.exe while running → exits silently, primary
      keeps working.
- [ ] Tray menu: Check state shows live status; Quit ends the agent cleanly.

### Phase 2 — recorder HUD

- [ ] Pressing Right-Ctrl+Y shows a small dark bar at the bottom-center of the
      screen you're looking at (multi-monitor: it follows the foreground app).
- [ ] While talking: red REC lamp blinks, waveform bars move with your voice,
      MM:SS counter counts up.
- [ ] Press again → bar switches to amber "transcribing…", then disappears
      when the text lands.
- [ ] The bar NEVER steals focus: keep typing in another app's text field,
      start a dictation, finish — your cursor never jumped, no keystrokes lost.
- [ ] The bar does not appear in Alt-Tab or the taskbar; clicking where it was
      doesn't focus it.
- [ ] Empty tap-tap shows the bar only for a blink and pastes nothing.

## Logs & diagnostics

- Event log (never contains dictated words):
  `%LOCALAPPDATA%\UFlow\logs\uflow.log`
- Built-in diagnostics, from a normal cmd.exe in the app folder:

  ```
  UFlow.exe --self-check
  ```

  Runs the pure-logic battery PLUS Windows-side checks: sherpa-onnx native
  DLL loading, microphone enumeration, model artifact status. Exit code 0 =
  all good.

- Disable launch-at-login registration for a test run:
  set environment variable `UFLOW_NO_AUTOSTART=1` before launching.

## Notes & known Phase-1 limits

- Launch-at-login writes the standard `HKCU\...\Run` key (`UFlow`) on first
  start, ON by default per contract. Remove it there if you don't want it.
- "Open UFlow" and "Settings" menu items are visible placeholders until
  Phases 3–4 deliver those surfaces.
- No sounds yet (Phase 4 ports SoundKit); the HUD uses functional placeholder
  colors until the token port; dictionary correction applies from Phase 3.
- Model quality: Premium (Parakeet TDT 0.6B v2 int8), English-only, fixed.
- Uninstall today = delete the app folder + `%LOCALAPPDATA%\UFlow` +
  the `UFlow` Run-key value. (The Phase-5 Inno Setup installer automates this.)

## Building from source

On any OS with .NET SDK 8:

```sh
dotnet build UFlow.sln
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj     # pure-logic suite (12 tests)
dotnet publish src/UFlow/UFlow.csproj -c Release -r win-x64 --self-contained true -o handoff/app
```

Layout mirrors the macOS original:

```
src/UFlow.Core/    pure logic: chord state machine, paths, model manifest,
                   event-only logging, self-check battery
src/UFlow/         Windows shell: WH_KEYBOARD_LL hook, WASAPI capture,
                   sherpa-onnx Parakeet engine, first-run model downloader,
                   clipboard paste-injection, session controller, tray UI
tests/UFlow.Tests/ cross-platform unit tests for the core
tools/             API-surface inspection helpers used during development
scripts/env.sh     workspace-local .NET toolchain bootstrap (build machine)
```

---

## Linux (first real-desktop validation)

Built and cross-compiled, never yet run on a real Linux desktop — this list
is that first session. Run `./UFlow-linux-x64 --self-check` first and keep
its output; `~/.local/share/UFlow/logs/uflow.log` is the artifact to send.

### X11 session (Ubuntu on Xorg, Plasma X11, Xfce, Cinnamon, MATE)

- [ ] `--self-check`: `PASS Right-Ctrl+Y can be grabbed`, both speech libs load.
- [ ] First launch opens the window; app-menu entry and
      `~/.config/autostart/uflow.desktop` exist and point at the binary.
- [ ] Dictate into gedit / Kate / Firefox / Chrome / VS Code → lands at cursor.
- [ ] Dictate into GNOME Terminal / Konsole / kitty / Alacritty → lands
      (Ctrl+Shift+V path).
- [ ] Clipboard before == clipboard after (restore works).
- [ ] **Left-Ctrl+Y still does Redo** in an editor (replayed, not eaten).
- [ ] Plain `y` typing unaffected; holding Right-Ctrl+Y does not type `yyyy`.
- [ ] Toggle with CapsLock on and with NumLock on.
- [ ] Hold mode (`"HotkeyMode": "Hold"`): records only while held.
- [ ] Mic level moves the VU / HUD waveform on PipeWire *and* PulseAudio.
- [ ] Second launch → window comes forward; `--toggle` starts/stops dictation.
- [ ] Quit from the window/tray, relaunch → starts cleanly (no stale-socket error).

### Wayland session (stock GNOME / KDE)

- [ ] Launch shows the Wayland notice with the exact `--toggle` command.
- [ ] Custom desktop shortcut bound to `… --toggle` starts/stops dictation.
- [ ] With `ydotool` (daemon running): text pastes into native Wayland apps.
- [ ] Without it: transcript is on the clipboard, Ctrl+V pastes it.
