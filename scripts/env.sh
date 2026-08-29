# Source this before any dotnet command: keeps ALL toolchain state inside the
# workspace (no writes to $HOME), which the sandbox requires.
_uflow_env_src="${BASH_SOURCE[0]:-${(%):-%x}}"
export UFLOW_WS="$(cd "$(dirname "$_uflow_env_src")/.." && pwd)"
unset _uflow_env_src
export DOTNET_ROOT="$UFLOW_WS/.tools/dotnet"
export PATH="$DOTNET_ROOT:$PATH"
export DOTNET_CLI_HOME="$UFLOW_WS/.dotnet-home"
export NUGET_PACKAGES="$UFLOW_WS/.nuget"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
