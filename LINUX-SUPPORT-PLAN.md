# UFlow for Linux — support plan (proposal, not yet started)

This repo is named `UFlow_Win-Linux`, but as of this writing **no Linux code
exists**. Everything under `src/UFlow/` talks directly to Win32: the global
hotkey (`WH_KEYBOARD_LL` via `user32.dll`), audio capture (WASAPI via
NAudio), and paste-injection (`SendInput`). None of that runs on Linux, and
none of it fails gracefully there — it would need a real port, not a config
flag.

This document is that port's plan, for review before any code gets written.
Nothing here is implemented yet.

## Why this is a real port, not a tweak

Windows gives one app a single, stable, no-permission way to do each of
these things system-wide. Linux does not — the right mechanism depends on
whether the session is X11 or Wayland, and Wayland in particular restricts
background apps from doing any of this by design (a deliberate security
boundary, not a gap):

| Subsystem | Windows (current) | Linux equivalent | Cost |
|---|---|---|---|
| Global hotkey | `WH_KEYBOARD_LL` hook, no permission needed | X11: `XGrabKey`/`XRecord`. Wayland: no portable API — compositor-specific protocols, or the `GlobalShortcuts` XDG desktop portal (GNOME/KDE only, and even then only while the app is focused unless the portal grants a persistent binding) | High — two code paths, and Wayland's story is genuinely unsettled across desktop environments |
| Audio capture | WASAPI (NAudio) | PulseAudio or PipeWire (via `libpulse`/`libpipewire` P/Invoke, or a wrapper NuGet if one exists for .NET) | Medium — well-trodden ground, but a new capture backend, not a config change |
| Paste-injection | `SendInput` | X11: XTest extension. Wayland: no portable synthetic-input API — `ydotool` (needs a privileged background daemon) or per-compositor virtual-keyboard protocols | High — same Wayland restriction as the hotkey, for the same reason |
| Tray icon | Avalonia's own `TrayIcon` control | Already cross-platform in Avalonia (StatusNotifierItem over D-Bus) | Low — this one is likely close to working today |
| First-run model download, settings/history/dictionary storage | Plain file I/O + HTTP | Same APIs, different path (`~/.local/share/UFlow/` instead of `%LOCALAPPDATA%`) | Low — `AppPaths.cs` already isolates this; needs a Linux branch, not a rewrite |
| Distribution | Single self-contained exe | AppImage (works everywhere, no install) vs. a `.deb`/Flatpak (better desktop integration, more packaging work) | Medium — pick one to start; AppImage is the closest analog to "one file, double-click" |

Net: **tray icon and storage paths are cheap. Hotkey and paste-injection
are the hard parts, and Wayland is the reason why** — not a Linux-in-general
problem, a Wayland-specific one. X11 support alone is a much smaller lift
than "Linux" as a whole.

## Proposed phases

1. **X11-only hotkey + paste-injection spike.** Prove the mechanism works
   at all before restructuring anything: a throwaway console app that grabs
   a chord via `XGrabKey` and injects text via XTest. No UFlow integration
   yet. This is the phase that determines whether the rest of the plan is
   realistic on the timeline anyone wants.
2. **Audio capture backend.** PulseAudio/PipeWire capture behind the same
   interface `AudioCaptureService` already exposes, so `SessionController`
   doesn't need to change. Same "wrap every failure into
   `MicUnavailableException`" contract as today.
3. **Platform abstraction layer.** Right now `src/UFlow/` assumes Windows
   throughout (folder is literally `Win32/`). This phase splits it: a
   `Platform.Windows` / `Platform.Linux` split behind small interfaces
   (`IHotkeySource`, `IAudioCapture`, `IPasteInjector`) that
   `SessionController` and `KeyboardHook`'s callers depend on instead of
   the concrete Windows types. `TriggerStateMachine` itself is already
   pure/platform-free — it needs no changes.
4. **Wire the Linux backends behind that abstraction**, using what phase 1
   proved.
5. **Packaging + a Linux CI runner.** `release.yml` gains a `linux` job
   next to `windows`, publishing an AppImage. This is also the point where
   `--self-check` needs Linux-specific checks (X11 display present, audio
   device enumerable, etc.), mirroring what `WindowsDiagnostics.cs` does.
6. **Wayland**, as a separate follow-up once X11 is solid — likely via the
   `GlobalShortcuts` portal for the hotkey and accepting that some
   compositors won't support it at all yet.

## What this needs that isn't code

- **A real Linux machine (or VM) to test on**, ideally with both an X11 and
  a Wayland session available. Everything in this plan that touches the
  hotkey or paste-injection is fundamentally unverifiable without one —
  same limitation this session already has for Windows validation, just
  for a second platform.
- **A decision on which Linux to target first.** "Linux" isn't one thing —
  X11-only GNOME/KDE covers the most ground with the least Wayland pain;
  targeting Wayland from day one roughly doubles phases 1 and 4.
- **A packaging decision** (AppImage vs. deb vs. Flatpak) before phase 5,
  since it affects how `--self-check` and first-run model download behave
  post-install.

## Recommendation

Start with phase 1 alone, scoped as a single throwaway spike, before
committing to the rest — it's the cheapest way to find out whether the
X11 hotkey + injection mechanism actually feels as instant as the Windows
version does, which is the whole point of this app. Everything past that
should wait for explicit go-ahead once phase 1's results are in.
