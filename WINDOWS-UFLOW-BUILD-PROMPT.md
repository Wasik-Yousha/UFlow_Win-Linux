# BUILD PROMPT — UFlow for Windows

Read this entire document before writing any code. It is the complete contract.
Nothing here is optional or negotiable unless you surface a concrete blocker first.

---

## 1. What you are building

A Windows desktop app that is a **pixel-faithful port of UFlow**, an existing
macOS dictation tool. Push-to-talk dictation: press **Right-Ctrl + Y**, talk,
press again, and your words are typed into whatever app your cursor was in.
Everything runs **on-device**. There is **no server**, **no account**, **no
subscription**, and **no telemetry** — ever.

The product's identity: *"Too broke for Wispr Flow? Same."* Free, private,
instant, offline after install. It looks like a vintage boombox because the
author wanted it to — that aesthetic is load-bearing, not decoration.

## 2. Source of truth (files the user has placed in `reference/macos/`)

**Build order matters: CORE FIRST, SKIN LATER.** The user's explicit vision,
matching how the macOS original was actually built: perfect the invisible
dictation engine and HUD before any fancy window exists. The boombox main
window, history UI, and dictionary UI come in a later phase, driven by
screenshots the user will supply then.

For Phases 1–2 you need nothing visual from the reference. The following files
become relevant at the phases noted — read them when you reach those phases:

| File | Needed at |
|---|---|
| `reference/macos/TranscriptProcessor.swift` | Phase 3 — dictionary correction engine's EXACT semantics: whole-word, case-insensitive, longest-match-wins, single pass, glue-tolerant separators ("cloudcode" matches "cloud code"), lookaround boundaries. Reimplement faithfully, keep the self-check tests |
| `reference/macos/DesignTokens.swift` | Phase 4 — every color/radius/spacing/font value, VERBATIM, light/dark pairs included |
| `reference/macos/SoundKit.swift` | Phase 4 — synthesized key-click DSP math so sounds are recognizable twins |
| `reference/macos/docs/*.png` | Phase 4 — the pixel targets |
| `reference/macos/README.md` | Anytime — behavior truth and product voice |

During Phases 1–2, use plain functional placeholder styling for the HUD
(correct layout and behavior, simple colors). Do not invest hours matching
pixels yet.

## 3. Locked technology decisions (do not revisit)

| Concern | Choice |
|---|---|
| Language/framework | **C# / .NET 8 LTS** |
| UI framework | **Avalonia UI 11** (custom-drawn controls; no Electron, no WebView, no MAUI) |
| Drawing | Avalonia `Canvas`/custom controls via Skia — VU meter needle, seven-segment counter, speaker grilles are all code-drawn |
| Audio capture | **NAudio** (WASAPI), 16 kHz mono float conversion for the model |
| Speech AI | **NVIDIA Parakeet TDT 0.6B v2, int8 ONNX** via **sherpa-onnx** native runtime (P/Invoke or its .NET bindings). English-only. Batch decode on stop (matches UFlow UX: text lands after stop) |
| Model distribution | **Bundled inside the installer** (~750 MB installer total). No first-run downloads |
| Keyboard hook | `SetWindowsHookEx(WH_KEYBOARD_LL)` — consume ONLY the chord's Y keyDown when Right-Ctrl is held; pass everything else through untouched |
| Paste injection | Clipboard write (save/restore previous clipboard) → small settle delay → synthetic **Ctrl+V** via `SendInput` with a private source abstraction → restore clipboard only if unchanged meanwhile (change-counter equivalent: sequence number) |
| Autostart | `HKCU\...\Run` registry key, ON by default |
| Installer | Inno Setup, installs to `%LOCALAPPDATA%\Programs\UFlow`, model to `%LOCALAPPDATA%\UFlow\models\parakeet-v2\`, clean uninstaller removes both + Run key |
| OS floor | Windows 10 x64 (1709+) and Windows 11 |

## 4. The behavioral contract (port these exactly)

1. **Tray-only agent.** Runs at login silently. No taskbar app icon, no window
   at startup. Tray icon = mic glyph; menu: Open UFlow, Settings, Check state,
   Quit. Closing the main window keeps the agent alive.
2. **Trigger: Right-Ctrl + Y, toggle mode.** Tap once → recording starts.
   Tap again → stop → transcribe → paste. (Hold-to-talk exists in code behind
   a setting but toggle is default.) Plain Y, plain Right-Ctrl, and every other
   key combo pass through untouched.
3. **Never steal focus.** The HUD is a `WS_EX_NOACTIVATE | WS_EX_TOPMOST |
   WS_EX_TOOLWINDOW` layered window shown without activation. The main window
   opens only by explicit user request. The app never calls SetForegroundWindow
   outside the user's own "Open UFlow" action.
4. **HUD during recording** (only when hotkey-started, not window-started):
   boombox module strip — REC lamp blinking while recording, cream level well
   with scrolling waveform fed by real mic RMS, seven-segment MM:SS counter,
   transcribing phase variant. Sizes/colors from the tokens file.
5. **Session lifecycle:** start capture instantly on tap #1 (recording starts
   before any model work); on tap #2 finalize decode, run the dictionary
   correction pass, then inject. Empty transcript → touch nothing, no paste,
   no clipboard change.
6. **Injection rules:** text lands where the cursor was. If the foreground app
   changed mid-dictation, still deliver via clipboard and SKIP restore (leave
   transcript on clipboard as safety net). Elevated (run-as-admin) target
   windows: detect and fail silently — never crash, never half-paste.
7. **Dictionary** (UI + engine): term entries bias nothing on Windows (Parakeet
   has no context bias API — skip gracefully) but ARE enforced by the
   post-pass; fix entries (`heard => written`) enforced always. Same risk
   warnings in the editor (too-short entries, ordinary-word warning via a
   spellcheck heuristic). File format identical:
   `%APPDATA%\UFlow\dictionary.txt` with `#` comments, `!` disables, `=>`/`->`.
8. **History**: `transcripts.json`, newest-first, capped 1000 records, each
   storing engine name, duration seconds, text, applied corrections
   (`heard→written ×count`). Searchable list, copy button, delete, delete-all.
9. **Settings page**: trigger picker (Right-Ctrl default; allow Left-Ctrl,
   Right-Alt, Caps Lock alternatives), model quality (Premium fixed for now),
   Launch-at-login toggle, transport-sounds toggle, appearance
   System/Light/Dark, show-tray-icon toggle, Reveal dictionary file.
10. **Sounds**: synthesized clicks on record-down, stop-down, key-up, tab
    switch, copy, add, delete, error — same voices as SoundKit.swift. Global
    mute toggle honored. Pre-render and cache at startup.
11. **Appearance**: every color is a Light/Dark pair from the tokens file;
    System/Light/Dark override applies to all windows incl. HUD.
12. **Single instance**: named mutex; second launch focuses existing agent.
13. **Privacy**: mic used only while recording; nothing leaves the machine;
    no analytics of any kind; transcripts stored only in local JSON.

## 5. Architecture (mirror the macOS structure)

```
src/UFlow/
  Program.cs                 // entry, mutex, tray bootstrap, DI wiring
  App.axaml                  // Avalonia app
  Core/
    Hooking/KeyboardHook.cs       // WH_KEYBOARD_LL, chord state machine, edge events
    Audio/AudioCaptureService.cs  // NAudio WASAPI → 16k mono float chunks + level events
    Speech/ParakeetEngine.cs      // sherpa-onnx load/stream/decode, lazy init
    Injection/ClipboardPaster.cs  // snapshot → write → settle → Ctrl+V → guarded restore
    Text/CorrectionEngine.cs      // faithful regex port + self-checks
    Text/DictionaryStore.cs       // parse/serialize/watch dictionary.txt
    Store/TranscriptStore.cs
    Store/AppSettings.cs
    Platform/LoginItem.cs         // HKCU Run key
    Platform/SingleInstance.cs
  UI/
    Tray/TrayService.cs
    Hud/HudWindow.cs (+axaml)     // nonactivating topmost, phases, waveform, counter
    MainWindow/…                  // DeckView, TranscriptionsView, DictionaryView,
                                  // SettingsView, Controls (VU meter, SevenSegmentClock,
                                  // SpeakerGrille, HardwareKey, SilkLabel …)
```

Non-negotiable engineering bars:
- Recording start latency < 150 ms from key press (capture immediately, model
  work happens on stop).
- After-stop latency: ≤ 2 s per minute of speech on a modern quad-core.
- Idle RAM ≤ 100 MB before first dictation; model pages in on demand.
- Per-monitor DPI awareness (PerMonitorV2 manifest) — VU needle crisp at
  100/125/150 %.
- All hooks/filters must have re-entrancy guards; hook thread never blocks
  (marshal to worker threads).
- Graceful degradation everywhere: no mic → friendly screen; elevated target →
  silent skip; sherpa init failure → visible error state, retry button.

## 6. Delivery phases (build in this order, each ends runnable)

- **Phase 1 — The seamless core (the whole point):** tray agent + Right-Ctrl+Y
  toggle hook + instant capture + Parakeet decode + paste-at-cursor.
  Acceptance: from cold start with no window ever shown, dictate into
  Notepad, Chrome, VS Code, Word, Slack — text lands at the cursor every
  time; clipboard restored; plain Y typing unaffected; empty dictation pastes
  nothing; rapid double-tap cannot corrupt a session; app never appears in
  Alt-Tab during dictation. Hammer this until boring.
- **Phase 2 — HUD:** floating recorder bar with REC lamp, live waveform from
  real mic level, MM:SS counter, and a transcribing state — functional styling
  first, never focus-stealing, correct across multiple monitors and DPI scales.
- **Phase 3 — Memory & vocabulary:** transcript history saved to JSON
  (newest-first, capped), dictionary correction engine ported exactly
  (terms + fixes + risk warnings) applied to every transcript before paste,
  minimal tray-menu settings (autostart, quit).
- **Phase 4 — The boombox window:** full main-window UI built from the user's
  screenshots and the token/sound reference files: deck, VU meter with real
  ballistics, seven-segment counter, history view, dictionary CRUD editor,
  settings page, light/dark parity.
- **Phase 5 — Ship:** Inno Setup installer with bundled model + clean
  uninstaller; autostart; single-instance; README with requirements card
  (Win10/11 x64 · 4 GB min / 8 GB comfy · ~750 MB disk · no GPU · offline).

## 7. Do NOT

- Do not use Electron, Tauri, WebView2, Flutter, or any browser-in-a-box.
- Do not send audio/text anywhere; no network calls at runtime at all.
- Do not log dictated content. Logs record events, never words.
- Do not invent visual values when porting the real design in Phase 4 — every
  token comes from the reference file and the user's screenshots. (Phases 1–3
  may use plain placeholder styling.)
- Do not weaken the correction-engine semantics to make your regex easier.
- Do not activate/foreground any window during dictation. Ever.

## 8. Definition of done

**Core milestone (Phases 1–2):** a stranger presses Right-Ctrl+Y anywhere on
Windows, talks, presses again — their words appear exactly where their cursor
was, in under two seconds, with a small recorder bar that blinked while they
spoke and never stole focus from what they were doing. Every single time.
Boring to use because it never fails.

**v1.0 (all phases):** that same stranger installs one file, and later gets
the full boombox window — history, dictionary, settings — matching the
screenshots the user supplies at Phase 4.
