#!/usr/bin/env bash
#
# UFlow for Linux — installer. Paste this one line into a terminal:
#
#   curl -fsSL https://raw.githubusercontent.com/Wasik-Yousha/UFlow_Win-Linux/main/scripts/install-linux.sh | bash
#
# Downloads the latest release, checks it against the published SHA256SUMS,
# installs it for you only (no root for the app itself), adds it to your app
# menu, and starts it. The one part that needs root is the one-time keyboard
# permission (see linux-setup.sh); it asks first.
#
# Local testing:  ./scripts/install-linux.sh path/to/UFlow-linux-x64.tar.gz
set -euo pipefail

REPO="${UFLOW_REPO:-Wasik-Yousha/UFlow_Win-Linux}"
ASSET="UFlow-linux-x64.tar.gz"
APP_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/uflow-app"
BIN_DIR="$HOME/.local/bin"
DESKTOP_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/applications"
ICON_DIR="${XDG_DATA_HOME:-$HOME/.local/share}/icons/hicolor/256x256/apps"

say()  { printf '\033[1m==>\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m==>\033[0m %s\n' "$*" >&2; }
die()  { printf '\033[1;31m==>\033[0m %s\n' "$*" >&2; exit 1; }

[ "$(uname -s)" = "Linux" ] || die "This installer is for Linux. On Windows, see the README."
[ "$(uname -m)" = "x86_64" ] || die "UFlow for Linux is built for x86_64 (this is $(uname -m))."

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT

if [ $# -ge 1 ]; then
    TARBALL="$1"
    [ -f "$TARBALL" ] || die "No such file: $TARBALL"
    say "Using local package $TARBALL"
else
    say "Looking up the latest UFlow release"
    # The releases/latest redirect, not api.github.com: the API's 60 anonymous
    # calls an hour run out on shared networks.
    tag="$(curl -fsSLI -o /dev/null -w '%{url_effective}' "https://github.com/$REPO/releases/latest" || true)"
    tag="${tag##*/}"
    case "$tag" in v[0-9]*) ;; *) die "Could not find the latest release of $REPO. Check your connection and try again." ;; esac
    base="https://github.com/$REPO/releases/download/$tag"
    TARBALL="$WORK/$ASSET"
    say "Downloading UFlow $tag"
    curl -fL# "$base/$ASSET" -o "$TARBALL"
    if expected="$(curl -fsSL "$base/SHA256SUMS" 2>/dev/null | grep -F "$ASSET" | cut -d' ' -f1)" && [ -n "$expected" ]; then
        actual="$(sha256sum "$TARBALL" | cut -d' ' -f1)"
        [ "$actual" = "$expected" ] || die "Checksum mismatch — expected $expected, got $actual. Not installing."
        say "Checksum verified"
    else
        warn "No SHA256SUMS published for this release; skipping checksum check."
    fi
fi

say "Installing to $APP_DIR"
pkill -x UFlow 2>/dev/null || true
mkdir -p "$APP_DIR" "$BIN_DIR" "$DESKTOP_DIR" "$ICON_DIR"
tar -xzf "$TARBALL" -C "$WORK"
install -m 755 "$WORK/UFlow/UFlow" "$APP_DIR/UFlow"
install -m 755 "$WORK/UFlow/linux-setup.sh" "$APP_DIR/linux-setup.sh"
install -m 644 "$WORK/UFlow/uflow.png" "$ICON_DIR/uflow.png"
ln -sf "$APP_DIR/UFlow" "$BIN_DIR/uflow"
cat > "$DESKTOP_DIR/uflow.desktop" <<DESKTOP
[Desktop Entry]
Type=Application
Name=UFlow
Comment=Dictation that types where your cursor is
Exec="$APP_DIR/UFlow" %F
Icon=uflow
Terminal=false
Categories=Utility;Accessibility;
StartupWMClass=uflow
MimeType=audio/ogg;audio/opus;audio/x-opus+ogg;audio/mpeg;audio/mp4;audio/x-m4a;audio/aac;audio/wav;audio/x-wav;audio/flac;audio/x-flac;audio/webm;audio/amr;audio/3gpp;audio/x-ms-wma;audio/x-aiff;
DESKTOP
command -v update-desktop-database >/dev/null && update-desktop-database "$DESKTOP_DIR" 2>/dev/null || true

# ---------------------------------------------------------------- permissions
need_setup=0
id -nG "$USER" | tr ' ' '\n' | grep -qx input || need_setup=1
[ -w /dev/uinput ] || [ -e /etc/udev/rules.d/70-uflow-uinput.rules ] || need_setup=1
relogin=0
if [ "$need_setup" = 1 ]; then
    echo
    say "UFlow needs one-time permission to see the hotkey and press paste in other apps."
    echo "    It adds you to the 'input' group (any program running as you can then read"
    echo "    keystrokes — the Linux version of macOS 'Input Monitoring'). Needs your password."
    answer=y
    if [ -r /dev/tty ]; then
        printf '    Set it up now? [Y/n] '
        read -r answer </dev/tty || answer=y
    fi
    case "${answer:-y}" in
        [Nn]*) warn "Skipped. Run later: bash $APP_DIR/linux-setup.sh" ;;
        *) bash "$APP_DIR/linux-setup.sh" </dev/tty && relogin=1 ;;
    esac
fi

echo
say "Installed. UFlow is in your app menu, and 'uflow' runs it from a terminal."
if [ "$relogin" = 1 ]; then
    # The new group applies to new logins; sg gives it to this one launch.
    setsid sg input -c "\"$APP_DIR/UFlow\"" >/dev/null 2>&1 < /dev/null &
    say "Started for now. Log out and back in once so it keeps working after a restart."
else
    setsid "$APP_DIR/UFlow" >/dev/null 2>&1 < /dev/null &
    say "Started."
fi
echo "    Hold Right Ctrl, talk, let go. The first launch downloads the speech model (~661 MB)."
