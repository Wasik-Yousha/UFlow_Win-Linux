<p align="center">
  <img src="Assets/icons/UFlow-icon-1024.png" width="88" alt="">
</p>

<h1 align="center">UFlow for Windows and Linux</h1>

Dictation for Windows and Linux that looks like a boombox.
Press **Right-Ctrl + Y**,   talk,   press it again to STOP. The text lands where your cursor was, instantly.

### Too broke for Wispr Flow? Same. That's the entire origin story.

**Free.** Not free-trial, not free-tier. There is nothing to subscribe to, no account to make, and no server to send your voice to, because there is no server.

**Fast.** The model runs on your machine, not on somebody's GPU in Virginia. Transcription happens right after you stop talking — no upload, no queue, no spinner.

**[Download UFlow](../../releases/latest)** · Windows 10/11 x64 · Linux x64 · your voice never leaves the machine

A pixel-faithful port of [UFlow for macOS](https://github.com/Wasik-Yousha/UFlow), rebuilt on .NET 8 + Avalonia 11 with NVIDIA Parakeet TDT 0.6B v2 (int8 ONNX) via sherpa-onnx.

<img src="docs/screenshots/window-light.png" width="820" alt="UFlow's boombox window, light appearance">

## Status

| Phase | Scope | State |
|---|---|---|
| 1 | Seamless core: tray agent · Right-Ctrl+Y · instant capture · Parakeet decode · paste-at-cursor | ✅ built, needs your Windows validation |
| 2 | Recorder HUD (REC lamp, live waveform, seven-segment counter) | ✅ built |
| 3 | History + the dictionary correction engine | ✅ built, 21 behaviour cases green |
| 4 | Boombox main window (deck, VU meter, transcriptions, dictionary) | ✅ built, needs your Windows eyes |
| 5 | Inno Setup installer, autostart polish | ⏳ |
| Linux | X11 chord grab · PulseAudio/PipeWire capture · XTest paste · XDG autostart · `--toggle` for Wayland | ✅ built and cross-compiled, **not yet run on a real Linux desktop** — needs validation |

## Why it looks like this

Every dictation app is a grey pill in the system tray. This one is shaped like the stereo the macOS original grew up with, ported key-for-key.

The VU needle is real. It reads your actual mic level, with proper ballistics — fast attack, slow release — so quiet speech still moves it.

## Using it

Hit `Right-Ctrl`+`Y` anywhere. Say your thing. Hit it again. Your words get typed into whatever you were using — the email, the terminal, the text field. Not the clipboard. Where the cursor actually was.

That's toggle mode, the default. Hold-to-talk is also built in — recording runs only while the chord is physically held, and stops the instant you let go — switch to it by setting `"HotkeyMode": "Hold"` in `%LOCALAPPDATA%\UFlow\settings.json` (`~/.local/share/UFlow/settings.json` on Linux; same philosophy as the dictionary: a plain, hand-editable file, no settings dialog needed for a two-value switch).

If you'd rather see what you're doing, the tray icon (or **Open UFlow**) opens the boombox: the hardware deck with RECORD/STOP, the VU meter, and the seven-segment counter — then TRANSCRIPTIONS and DICTIONARY below it.

Recordings started from the window go to history instead of being typed somewhere, which is what you want when UFlow itself is focused.

<img src="docs/screenshots/window-dark.png" width="820" alt="UFlow's boombox window, dark appearance">

Light and dark are switchable in **Settings**, independently of the OS theme.

## The dictionary

Every dictation tool on earth writes **cloud code** when you say *Claude Code*. And *Anthropic* comes out as "anthropic", "entropic", or worse.

So there's a dictionary. You can add a word you want it to know (`Anthropic`), or a correction pair (`cloud code` → `Claude Code`). It does both, and it needs both. Feeding words to the engine before it listens makes it *lean* toward them, but that's a hint, not a promise. The find-and-replace pass afterwards is the part that actually guarantees anything.

<img src="docs/screenshots/dictionary.png" width="820" alt="UFlow's dictionary tab">

The replace pass is fussier than it looks. `Claude Code` also catches `cloudcode`, `Cloud-Code` and `CloudCode`, because these models love gluing words together. But it will never touch `Cloudflare`, or the plain word `cloud`, because it requires the whole phrase. Longest match wins, one pass only, so rules can't cascade into each other and produce nonsense.

If you try to add an ordinary English word it'll warn you, because a rule for "the" would ruin your day.

When something gets corrected, the history tells you:

> **CORRECTED**  `claude-code → Claude Code ×2`

The dictionary is just a text file. Edit it in the app or in your editor, whichever:

```
%LOCALAPPDATA%\UFlow\dictionary.txt          (Windows)
~/.local/share/UFlow/dictionary.txt         (Linux)
```

```
Anthropic
Claude Code
cloud code => Claude Code
!clawed code => Claude Code      # leading ! keeps an entry but turns it off
```

Switch back to the app and it re-reads the file. All 21 of these behaviours are pinned by unit tests, so a change that would quietly start corrupting `Cloudflare` fails the build instead.

Full acceptance checklist for a manual test session: [docs/TESTING-CHECKLIST.md](docs/TESTING-CHECKLIST.md)

## Installing it

One file, that's the whole app: grab **`UFlow.exe`** (~51 MB) from [**Releases**](../../releases/latest) and double-click it. No installer, no .NET, nothing else.

Or skip the browser entirely from PowerShell:

```powershell
irm https://github.com/Wasik-Yousha/UFlow_Win-Linux/releases/latest/download/UFlow.exe -OutFile UFlow.exe
.\UFlow.exe
```

<details>
<summary>Why that's smoother than the browser download</summary>

<br>

Windows tags anything a browser downloads with a mark-of-the-web flag, and SmartScreen warns on unsigned exes carrying it (a code-signing certificate costs money this project does not have). `irm` doesn't set that flag.

If you do use the browser: SmartScreen will warn you the first time. Click **More info → Run anyway**. Nothing is being defeated here — you ran the app yourself — it's a warning that only exists because of how the file arrived.

</details>

### Verifying the download

Every release ships a `SHA256SUMS` next to `UFlow.exe`:

```powershell
$expected = (Invoke-RestMethod https://github.com/Wasik-Yousha/UFlow_Win-Linux/releases/latest/download/SHA256SUMS) -split ' ' | Select-Object -First 1
(Get-FileHash UFlow.exe -Algorithm SHA256).Hash.ToLower() -eq $expected
```

`True` means the file you have is byte-for-byte the one built on CI. It confirms the download arrived intact — it is not a signature, and it is not a substitute for code signing.

### Linux

One file again: grab **`UFlow-linux-x64`** from [**Releases**](../../releases/latest), make it executable, run it.

```sh
curl -LO https://github.com/Wasik-Yousha/UFlow_Win-Linux/releases/latest/download/UFlow-linux-x64
chmod +x UFlow-linux-x64
./UFlow-linux-x64
```

First launch adds UFlow to your app menu and to login autostart (`~/.config/autostart/uflow.desktop`), and opens the window — stock GNOME has no tray icon, so on Linux the window is how you know it's running. It needs X11, Xtst and PulseAudio-client libraries, which every mainstream desktop install already has (PipeWire desktops included — it serves the PulseAudio API).

Verify it with `sha256sum -c UFlow-linux-x64.sha256` after downloading that file from the same release.

**X11 sessions** get the full experience: Right-Ctrl + Y anywhere, text pasted at the cursor. Terminals get Ctrl+Shift+V instead of Ctrl+V, because that's what they listen for.

**Wayland sessions** (the default on recent GNOME and KDE) deliberately don't let apps grab global keys or type into other apps. So:

- Right-Ctrl + Y only works while an X11/XWayland app is focused. For a real global shortcut, bind `/path/to/UFlow-linux-x64 --toggle` in your desktop's keyboard settings (GNOME: Settings → Keyboard → Custom Shortcuts). Each press starts or stops dictation in the running app.
- Pasting into native Wayland apps needs [`ydotool`](https://github.com/ReimuNotMoe/ydotool) (any compositor) or `wtype` (wlroots compositors like Sway). Without either, the transcript lands on the clipboard and you press Ctrl+V yourself.
- Or pick "Ubuntu on Xorg" / "Plasma (X11)" at the login screen and none of this applies.

### First run

Downloads the speech model (~661 MB) quietly inside the app — no browser, no popups, resumable. Then: Right-Ctrl + Y anywhere, talk, Right-Ctrl + Y again.

### What it'll ask for

| | Why it needs it |
|:--|:--|
| Microphone | To hear you. |
| SmartScreen warning | Unsigned exe, see above — not a real permission, just a one-time click. |

## Building it

```powershell
git clone https://github.com/Wasik-Yousha/UFlow_Win-Linux.git
cd UFlow-Windows
scripts\build-windows.ps1        # restore + build + test + publish to handoff\app
handoff\app\UFlow.exe            # tray icon appears; no window opens
```

Cross-compiling from macOS/Linux (what this repo's own dev loop uses — keeps the whole .NET SDK and NuGet cache inside the workspace, nothing touches `$HOME`):

```sh
source scripts/env.sh
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj
scripts/make-handoff.sh
```

`UFlow.exe --self-check` runs the pure-logic battery (plus native/mic/model checks when run on real Windows) — the same check CI runs before every release ships. On Linux, `./UFlow-linux-x64 --self-check` checks the X display, the Ctrl+Y grab, the speech natives and the sound-server library instead.

`scripts/make-handoff.sh` cross-compiles both `UFlow.exe` and the Linux binary from any OS.

## How it was built

Ported from the [macOS UFlow](https://github.com/Wasik-Yousha/UFlow) Swift sources, built and debugged with [Claude Code](https://claude.com/claude-code) against the behavioral contract in `WINDOWS-UFLOW-BUILD-PROMPT.md`.

<details>
<summary>Where things are</summary>

<br>

```
src/UFlow.Core/       pure logic: chord state machine (toggle + hold-to-talk),
                      model manifest, paths, event-only logging, self-check
                      battery, the dictionary correction engine, transcript
                      sanitizer, history and settings (all pure, all unit-tested)
src/UFlow/            desktop shell: WH_KEYBOARD_LL hook / X11 key grab,
                      WASAPI / PulseAudio capture, Parakeet engine, first-run
                      downloader, clipboard paste-injection (SendInput / XTest),
                      session controller, tray, HUD
src/UFlow/Linux/      Xlib/XTest interop (the twin of src/UFlow/Win32/)
src/UFlow/UI/         Tok.cs (every colour, size, radius and duration),
                      the boombox window, and the deck hardware controls
tests/UFlow.Tests/    cross-platform unit tests (pure logic)
tools/                API-surface inspection helpers used during development
scripts/              env bootstrap (build machine), Windows build script
reference/macos/      the original's Swift sources this ports behavior from
docs/                 testing checklist, notes, README screenshots
```

</details>

## Privacy

- The microphone is used **only while recording**.
- Audio and transcripts never leave the machine. Ever. There is nothing to send them to.
- Transcripts are stored only on this machine, as plain JSON you can read or delete: `%LOCALAPPDATA%\UFlow\history.json` (`~/.local/share/UFlow/history.json` on Linux). **Delete all** empties it.
- Logs record events and error codes, never words: `%LOCALAPPDATA%\UFlow\logs\uflow.log` (`~/.local/share/UFlow/logs/uflow.log`).
- Every transcript is stripped of control and escape characters before it's saved or pasted — a stray one, from the engine or from a dictionary replacement, could do something clever wherever it lands (terminal emulators especially).

## What's not there yet

**No installer yet.** Phase 5 (Inno Setup, autostart polish) is in progress — for now it's a single portable exe.

**English only**, because that's the locale the model was trained for.

**Not code-signed**, see above.

**x64 only.** Untested on ARM64 Windows; no ARM64 Linux build.

**Linux is new and hasn't been run on a real desktop yet.** It builds, and CI checks the key grab and speech libraries under a virtual display, but nobody has dictated into a real app with it. Reports welcome. Wayland has the limits described above. Those come from Wayland itself, not from missing code here.

## License

[Apache License 2.0](LICENSE). Fork it, ship it, sell it — keep the notice and don't use the name to imply endorsement.

Issues and pull requests are welcome. Every merge goes through the maintainer, so expect a slow reply rather than no reply. If something is urgent to you, fork it — the license exists precisely so you never have to wait.

---

<sub>Ported from UFlow for macOS · built and debugged with Claude Code</sub>
