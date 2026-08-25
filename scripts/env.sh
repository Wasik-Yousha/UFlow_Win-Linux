# Source this before any dotnet command: keeps ALL toolchain state inside the
# workspace (no writes to $HOME), which the sandbox requires.
export UFLOW_WS="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
export DOTNET_ROOT="$UFLOW_WS/.tools/dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_HOME="$UFLOW_WS/.dotnet-home"
export NUGET_PACKAGES="$UFLOW_WS/.nuget"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
