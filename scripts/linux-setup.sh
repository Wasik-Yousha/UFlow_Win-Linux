#!/usr/bin/env bash
# UFlow for Linux — one-time permission setup.
#
# UFlow needs two things Linux keeps behind root, on both X11 and Wayland:
#
#   1. Read the keyboard (/dev/input/event*) so the hotkey works in every app,
#      including hold-to-talk, which needs to see the key being let go.
#   2. Write to /dev/uinput, a virtual keyboard, so it can press Ctrl+V in the
#      app you were typing in.
#
# Both are granted by putting you in the `input` group. Be aware of what that
# means: any program running as you can then read your keystrokes. That is the
# same access UFlow on macOS gets through "Input Monitoring".
#
# Run once:   bash scripts/linux-setup.sh
# Undo:       bash scripts/linux-setup.sh --undo
set -euo pipefail

RULE=/etc/udev/rules.d/70-uflow-uinput.rules
MODLOAD=/etc/modules-load.d/uflow-uinput.conf
USER_NAME="${SUDO_USER:-$USER}"

if [[ "${1:-}" == "--undo" ]]; then
  sudo rm -f "$RULE" "$MODLOAD"
  sudo gpasswd -d "$USER_NAME" input || true
  sudo udevadm control --reload-rules && sudo udevadm trigger
  echo "Removed. Log out and back in for the group change to take effect."
  exit 0
fi

echo "UFlow setup: adding $USER_NAME to the 'input' group and allowing /dev/uinput."
sudo usermod -aG input "$USER_NAME"
echo 'KERNEL=="uinput", GROUP="input", MODE="0660", OPTIONS+="static_node=uinput"' | sudo tee "$RULE" >/dev/null
echo uinput | sudo tee "$MODLOAD" >/dev/null
sudo modprobe uinput
sudo udevadm control --reload-rules
sudo udevadm trigger --name-match=uinput || sudo udevadm trigger

echo
ls -l /dev/uinput
echo
echo "Done. Log out and back in once so the new group applies to your session."
echo "(Until then, UFlow can still be started with:  sg input -c ./UFlow )"
