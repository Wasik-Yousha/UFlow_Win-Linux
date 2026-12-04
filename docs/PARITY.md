# UFlow for Windows and Linux vs UFlow for macOS

What this port has compared with the Mac app (1.5.3), where it differs, and how far each part has been tested.

**Status key:**
- ✅ = matches the Mac
- ≈ = same feature, different mechanism
- ✗ = not available

Tested on:
- **Linux:** Ubuntu 24.04, GNOME on Wayland, Intel i7-12700H, 16 GB.
- **Windows:** the build is compiled and packaged by CI, but not yet run on real Windows hardware.

## Dictation

| Feature | Port | Notes |
|:--|:--|:--|
| Hold a key, talk, let go, text typed at the cursor | ✅ | Default is hold Right Ctrl. The Mac's default is Fn, which PC keyboards don't send. |
| Hotkey choices, Record a shortcut…, Test light, tap-to-toggle | ✅ | Hold choices use PC modifiers (Ctrl, Alt, Shift, Win). |
| Mic opens on key-down (first word kept), Ctrl+C etc. ignored | ✅ | |
| Stuck-key recovery | ✅ | Windows polls `GetAsyncKeyState`; Linux reads the keyboard state with `EVIOCGKEY`. |
| The hotkey's key isn't typed into the app | ≈ | Windows swallows it. Linux can't: evdev only listens. The Settings page warns when a shortcut includes an ordinary key, and modifier-only holds (the default) are unaffected. |
| Paste into the app you were in | ≈ | Windows: clipboard plus a synthesized Ctrl+V. Linux: clipboard plus a virtual keyboard (uinput) pressing Shift+Insert by default, chosen in Settings. The clipboard is restored afterwards on both. |
| Ctrl+Alt+V pastes the last dictation again | ✅ | The Mac uses ⌃⌥V. |
| Empty dictation types nothing | ✅ | |
| Transcribing while you talk | ✅ | After 10 s, audio is cut at pauses and decoded as you speak. |
| Recorder bar (HUD) | ✅ | Ported from `HUDPanel.swift`. It never takes focus. On Linux it's a click-through utility window. |

## Speech engines

| Feature | Port | Notes |
|:--|:--|:--|
| English | ≈ | NVIDIA Parakeet TDT 0.6B v2 (int8) instead of Apple's on-device recognizer. A 661 MB one-time download. |
| Bangla, English + Bangla, English + Banglish, Automatic | ≈ | whisper.cpp with the Mac's Whisper models (the Mac's macOS 14 path). The Mac's newer Indic-Transcribe-Flex is CoreML-only. |
| How English vs Bangla is decided | ≈ | The Mac runs both engines at once. The port runs English first and Whisper only when needed, because two engines at once on a CPU slow each other down. An English word list stands in for Apple's word confidence. |
| Banglish romanizer | ✅ | Matches all 19 of the Mac's examples. |

## Clean-up

| Feature | Port | Notes |
|:--|:--|:--|
| Fillers, spoken padding, punctuation tidy | ✅ | Ported rule for rule, in the Mac's order. |
| Format for the app I'm in | ✅ | App kind is decided from the target process name on Windows. Linux has no reliable way to know the focused app's name, so formatting is generic there. |
| Clean up what I say (local LLM) | ≈ | Gemma 4 E2B Q4_0 through llama.cpp (LLamaSharp), CPU only. On the Mac's 135 test cases it produced 0 wrong outputs. Latency: p50 about 0.85 s on a quiet CPU. The layout (lists) pass often exceeds the time budget on a busy machine, and then falls back to the text without layout. |
| Polish like an editor | ✅ | Same results as the Mac's E2B numbers. |
| Larger models (E4B, 12B) | ≈ | Offered when memory allows; not tested. |
| Learn from my corrections | ✗ | Needs reading the text field after the paste; Linux has no API for it. |

## Window, history, dictionary

| Feature | Port | Notes |
|:--|:--|:--|
| Boombox window: deck, VU meter, counter, speakers, light and dark | ✅ | Linux uses condensed system fonts instead of SF. |
| Transcriptions: search, filter, copy, Correct text…, delete, corrected chips | ✅ | Every row says PARAKEET: the history doesn't record which engine was used. |
| Dictionary: words, corrections, voice shortcuts, plain-text file | ✅ | |
| Settings behind the gear, More settings | ✅ | "Show in menu bar" is left out: the tray icon is the app's only entry point. |
| Keep recordings | ✅ | |
| Update strip and one-click update | ✅ | Verified against `SHA256SUMS`, swapped in place, relaunched. |

## Voice notes

| Feature | Port | Notes |
|:--|:--|:--|
| Transcribe .opus / .m4a / .mp3 / .wav …, up to 15 min | ✅ | Windows decodes through Media Foundation; Linux through ffmpeg or GStreamer. |
| Open with UFlow | ✅ | Explorer's Open with list on Windows; the `.desktop` MimeType on Linux. |
| Drop on the window | ≈ | Windows only. Avalonia's X11 backend doesn't accept drops from other apps. |

## Not yet verified

- **Windows, all of it at runtime:** hotkey, paste, HUD focus, audio, and the llama.cpp and whisper natives loading.
- **Linux, live end to end:** the hotkey and paste into GNOME Terminal, a browser and VS Code. This needs `scripts/linux-setup.sh` first.
- **The HUD on a real compositor:** transparency, rounded corners, focus behaviour under Mutter.
- **Under real conditions:** progressive Bangla decoding with a live mic, clean-up under real memory pressure, and the updater against a real release.
