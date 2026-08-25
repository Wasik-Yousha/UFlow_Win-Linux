# UFlow for Windows — Phase 1 Core (handoff build)

Tray-only dictation agent: press **Right-Ctrl + Y**, talk, press again — your
words land where your cursor was. Everything runs on-device. No account, no
subscription, no telemetry.

This is **Phase 1 of 5** from `WINDOWS-UFLOW-BUILD-PROMPT.md`: the seamless
core. No recorder bar yet (Phase 2), no history/dictionary UI yet (Phase 3),
no boombox skin yet (Phase 4), no installer yet (Phase 5).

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

## Acceptance checklist (contract §6, Phase 1)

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

## Logs & diagnostics

- Event log (never contains dictated words):
  `%LOCALAPPDATA%\UFlow\logs\uflow.log`
- Built-in logic self-test, from a normal cmd.exe in the app folder:

  ```
  UFlow.exe --self-check
  ```

  Prints PASS/FAIL lines; exit code 0 = all good.

- Disable launch-at-login registration for a test run:
  set environment variable `UFLOW_NO_AUTOSTART=1` before launching.

## Notes & known Phase-1 limits

- Launch-at-login writes the standard `HKCU\...\Run` key (`UFlow`) on first
  start, ON by default per contract. Remove it there if you don't want it.
- "Open UFlow" and "Settings" menu items are visible placeholders until
  Phases 3–4 deliver those surfaces.
- No sounds yet (Phase 4 ports SoundKit); no HUD/recorder bar yet (Phase 2);
  dictionary correction applies from Phase 3.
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
