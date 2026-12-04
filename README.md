<p align="center">
  <img src="Assets/icons/UFlow-icon-1024.png" width="88" alt="">
</p>

<h1 align="center">UFlow for Windows and Linux</h1>

Dictation that looks like a boombox.
Hold **Right Ctrl**, talk, let go. The text lands where your cursor was.

### Too broke for Wispr Flow? Same. That's the entire origin story.

**Free.** Not a free trial and not a free tier. There's no subscription, no account, and no server to send your voice to, because there is no server.

**Fast.** The model runs on your machine. On a laptop CPU, 30 seconds of talking is typed about a second after you let go.

**[Download UFlow](../../releases/latest)** · Windows 10/11 x64 · Linux x64 (X11 and Wayland) · your voice never leaves the machine

This is the Windows and Linux edition of [UFlow for macOS](https://github.com/Wasik-Yousha/UFlow). It's ported feature for feature and rebuilt on .NET 8 and Avalonia 11:

- English speech recognition: NVIDIA Parakeet TDT 0.6B v2 (int8, sherpa-onnx)
- Bangla: whisper.cpp
- Optional clean-up: Gemma 4 running locally through llama.cpp

<img src="docs/screenshots/window-light.png" width="820" alt="UFlow's boombox window, light appearance">

## Using it

Hold `Right Ctrl` anywhere. A small recorder bar appears at the bottom of the screen:

<img src="docs/screenshots/hud-dark.png" width="330" alt="">

Say your thing and let go. Your words are typed into whatever you were using: the email, the terminal, the text field. They go where the cursor actually was, not just onto the clipboard.

- **Any shortcut.** Click the gear at the right of the tabs, then Shortcut.
  - **Hold** offers Right Ctrl, Right Alt, Right Shift, Right Win, the left-hand Ctrl, Alt and Win, and pairs such as Ctrl + Alt.
  - **And press** adds Space, a letter, a number, an F key or an arrow.
  - Anything else: **Record a shortcut…**, then press it.
  - A **Test** light shows when UFlow sees your key.
  - With a second key you can choose tap-to-toggle instead of hold.
- **Your first words are kept.** The mic starts the moment you press the key. Ctrl+C and other ordinary shortcuts are recognised and ignored.
- **`Ctrl+Alt+V` pastes your last dictation again**, for when an app swallowed the paste.
- **Pressing the key and saying nothing types nothing**, and leaves your clipboard alone.
- **The window.** Open it from the tray icon. It has RECORD and STOP keys, a real VU meter, and everything you've dictated. Dictation started from the window goes to the history instead of being typed somewhere else.

<img src="docs/screenshots/window-dark.png" width="820" alt="UFlow's boombox window, dark appearance">

## It cleans up after you

Every step can be switched off in Settings.

<img src="docs/screenshots/settings.png" width="820" alt="UFlow's settings">

- **Fillers and padding go.** "um", "you know", and *"so basically what I wanted to say is that…"* before what you actually say are dropped. Your own words are never changed.
- **Clean up what I say** (Settings → Clean-up). This is a small language model, Gemma 4 E2B, running on your computer. It removes stutters and slips ("at five, no sorry, at six" → "at 6") and adds punctuation.
  - UFlow checks every edit the model suggests before typing it. A word can only be removed when it's provably a slip; anything else the model changed is put back.
  - On the Mac version's 135 test cases it produced zero wrong outputs.
  - The model is a one-click download of 2.8 GB. It loads while you talk and unloads when idle.
- **It formats for the app you're in.**
  - No closing period on one-line chat messages.
  - No lists or line breaks in terminals, so a paste can't run a command.
  - Dictate into the middle of a sentence and the first word isn't capitalised.

## UFlow speaks Bangla 🇧🇩

Settings → Language, or tray → Language:

| Mode | Say *"My name is Yusha, mane amar nam Yusha"*, and UFlow types |
|:--|:--|
| **English** | Parakeet. Fastest, English only. |
| **Automatic (English + Bangla)** | English sentences stay English; anything with Bangla is typed in Bangla script |
| **English + Bangla** | My name is Yousha মানে আমার নাম ইউশা |
| **English + Banglish** | My name is Yousha mane amar nam Yousha |
| **Bangla** | Bangla script throughout |

- English sentences are typed by Parakeet straight away. Bangla goes to Whisper.
- Long Bangla is transcribed at each pause while you keep talking.
- The models are a one-time download of 540 MB or 640 MB, and work offline after that.
- Measured on Google FLEURS Bangla: 3% character error rate in Bangla mode.

Built on [whisper.cpp](https://github.com/ggml-org/whisper.cpp) with the [Bengali.AI 2023 winning model](https://huggingface.co/bengaliAI/tugstugi_bengaliai-asr_whisper-medium) and its [Bengali-English code-switch fine-tune](https://huggingface.co/kayees/whisper-medium-bn-en-cs) (both Apache-2.0).

## Voice notes

Transcribe a WhatsApp or Telegram voice note (.opus), an .m4a, .mp3, .wav or most other audio, up to 15 minutes, offline. They go through the same models and clean-up as dictation. Any of these works:

- the tray's **Transcribe Voice Note…**
- **Open with → UFlow** in Explorer or your file manager
- dropping the file on the window (Windows)

The text lands in the history and on your clipboard.

## The dictionary

Every dictation tool on earth writes **cloud code** when you say *Claude Code*. So there's a dictionary with three kinds of entry:

- **Word:** a word you want it to know (`Anthropic`)
- **Correction:** a correction pair (`cloud code` → `Claude Code`)
- **Shortcut:** a voice shortcut. Say "my email", get your address.

<img src="docs/screenshots/dictionary.png" width="820" alt="UFlow's dictionary tab">

`Claude Code` also catches `cloudcode`, `Cloud-Code` and `CloudCode`. It will never touch `Cloudflare` or the plain word `cloud`, because it requires the whole phrase. The longest match wins and it makes one pass only, so rules can't cascade into nonsense. When something gets corrected, the history says so:

> **CORRECTED**  `claude-code → Claude Code ×2`

The dictionary is a plain text file. Edit it in the app or in your editor; UFlow re-reads it when you switch back.

```
Anthropic
Claude Code
cloud code => Claude Code
@my email => me@example.com
@my signature => Best,\nYusha
!clawed code => Claude Code      # a leading ! keeps an entry but turns it off
```

## Installing it

### Windows

One file is the whole app. Get **`UFlow.exe`** from [**Releases**](../../releases/latest) and double-click it. There's no installer and no .NET to install. You can also download it from PowerShell:

```powershell
irm https://github.com/Wasik-Yousha/UFlow_Win-Linux/releases/latest/download/UFlow.exe -OutFile UFlow.exe
.\UFlow.exe
```

The exe is unsigned, so SmartScreen warns the first time after a browser download: click **More info → Run anyway**. `irm` downloads don't carry that warning. Bangla and Clean-up need the [Microsoft Visual C++ 2015–2022 runtime (x64)](https://aka.ms/vs/17/release/vc_redist.x64.exe), which most PCs already have; UFlow says so if it is missing. English dictation works without it.

### Linux

```sh
curl -fsSL https://raw.githubusercontent.com/Wasik-Yousha/UFlow_Win-Linux/main/scripts/install-linux.sh | bash
```

The installer:
- puts UFlow in `~/.local/share/uflow-app`, adds `uflow` to `~/.local/bin`, and adds a menu entry
- checks the download against `SHA256SUMS`
- asks once to set up keyboard access (see below)

What it needs:

- **Core app** (English dictation, the window): any x64 distro from the last decade (glibc 2.17+).
- **Bangla and Clean-up:** glibc 2.34+ and `libgomp1`. That means Ubuntu 22.04+, Debian 12+, Fedora 35+ or Mint 21+; desktop installs already have both. On older systems those two features say they're unavailable, and English keeps working.
- **Microphone:** `libpulse`, which every desktop distro ships (PipeWire's Pulse layer counts).
- **Voice notes other than .wav:** `ffmpeg` or GStreamer.

**The one-time permission.** Linux keeps two things behind root, on both X11 and Wayland:
- seeing the hotkey in every app
- pressing paste in the app you were typing in

`scripts/linux-setup.sh` grants both by adding you to the `input` group and allowing `/dev/uinput`. Log out and back in once afterwards. That's the Linux equivalent of macOS "Input Monitoring": any program running as you can then read keystrokes. `linux-setup.sh --undo` removes it.

**Paste keys.** By default UFlow pastes with **Shift+Insert**, which works in terminals as well as editors and browsers. If an app ignores it, choose Ctrl+V under Settings → More settings → Paste with.

### Updates

UFlow asks GitHub every few hours for the latest version number; nothing else is sent. When one is out, click **Update now** in the window or the tray. UFlow downloads it, checks it against the release's `SHA256SUMS`, replaces itself and reopens. You can turn this off under Settings → More settings → Check for updates.

### Verifying a download yourself

Every release ships a `SHA256SUMS`. On Windows:

```powershell
$expected = (Invoke-RestMethod https://github.com/Wasik-Yousha/UFlow_Win-Linux/releases/latest/download/SHA256SUMS) -split ' ' | Select-Object -First 1
(Get-FileHash UFlow.exe -Algorithm SHA256).Hash.ToLower() -eq $expected
```

On Linux: `sha256sum -c --ignore-missing SHA256SUMS`. A match means the file is the one CI built. It's an integrity check, not a code signature.

### First run

UFlow downloads the speech model (661 MB) inside the app; the download resumes if interrupted. After that, hold Right Ctrl anywhere and talk.

## Privacy

- The microphone is used **only while recording**.
- Audio and transcripts never leave the machine.
- The history is plain JSON you can read or delete:
  - Windows: `%LOCALAPPDATA%\UFlow\history.json`
  - Linux: `~/.local/share/UFlow/history.json`
- Recordings are kept only if you turn on **Keep recordings on this computer**.
- Logs record events and error codes, never your words.
- Every transcript is stripped of control and escape characters before it's saved or typed, so a stray one can't do anything clever in a terminal.

## Differences from the Mac version

See [docs/PARITY.md](docs/PARITY.md) for the full list. In short:

- English uses NVIDIA Parakeet instead of Apple's recognizer.
- Bangla uses the Whisper models from the Mac's macOS 14 path. The newer Indic-Transcribe-Flex model is CoreML-only.
- Clean-up runs on the CPU, not on a GPU.
- **Learn from my corrections** isn't here, because Windows and Linux give no reliable way to read the text field after the paste.
- On Linux, files can't be dropped on the window: the UI toolkit's X11 backend doesn't accept drops. Use the tray or Open with instead.

## Building it

```sh
git clone https://github.com/Wasik-Yousha/UFlow_Win-Linux.git
cd UFlow_Win-Linux
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj    # .NET 8 SDK
scripts/package-linux.sh                            # dist/UFlow-linux-x64.tar.gz
```

On Windows, `scripts\build-windows.ps1` restores, tests and publishes `UFlow.exe`. Tagging a version builds both on CI and attaches them, with `SHA256SUMS`, to a release.

Developer switches:
- `UFlow --self-check`: native libraries, mic, model, keyboard and uinput
- `--transcribe <files>`
- `--transcribe-lang <mode> <files>`
- `--cleanup-eval`: the Mac's clean-up test cases against the real model

<details>
<summary>Where things are</summary>

<br>

```
src/UFlow.Core/     pure logic, all unit-tested: hotkey state machine, text
                    pipeline (fillers, padding, punctuation, app formatting),
                    dictionary engine, clean-up guard and prompts, Bangla
                    routing and romanizer, history, settings, updater rules
src/UFlow/          the app: Parakeet, Whisper and Gemma runtimes, session
                    controller, updater, tray, HUD, boombox window, Settings
src/UFlow/Platform/ Windows (low-level hook, WASAPI, clipboard paste) and
                    Linux (evdev, uinput, PulseAudio, XDG autostart) backends
tests/UFlow.Tests/  unit tests plus headless renders of every screen
scripts/            Linux setup, installer and packaging; Windows build
reference/macos/    the Swift sources this ports behaviour from
```

</details>

## License

[Apache License 2.0](LICENSE). Fork it, ship it, sell it — keep the notice and don't use the name to imply endorsement.

Issues and pull requests are welcome. Every merge goes through the maintainer, so expect a slow reply rather than no reply. If something is urgent to you, fork it — the license exists precisely so you never have to wait.

---

<sub>Ported from UFlow for macOS · built and debugged with Claude Code</sub>
