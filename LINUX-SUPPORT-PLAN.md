# Linux support: done

This was the plan for a Linux backend. It has shipped since 0.5:

- the hotkey: evdev
- paste: a uinput virtual keyboard
- the mic: PulseAudio/PipeWire
- start at login: XDG autostart
- one instance at a time: a lock file and a socket
- an installer and a self-updater

See the README's Linux install section and [docs/PARITY.md](docs/PARITY.md) for what matches the Mac app and what is still unverified.
