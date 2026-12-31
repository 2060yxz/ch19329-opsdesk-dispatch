#!/usr/bin/env bash
# 题包本地运行脚本（开发用）：起派单源 mock + 派单台应用，Ctrl-C 退出。
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
export PATH="$HOME/.dotnet:$PATH"
export DOTNET_CLI_TELEMETRY_OPTOUT=1
export DOTNET_NOLOGO=1

FEED_PORT="${FEED_PORT:-5098}"
APP_PORT="${APP_PORT:-5180}"

dotnet build "$HERE/env/src/OpsFeed.Mock/OpsFeed.Mock.csproj" -c Release -v q --nologo
dotnet build "$HERE/env/src/OpsDesk/OpsDesk.csproj" -c Release -v q --nologo

ASPNETCORE_URLS="http://127.0.0.1:$FEED_PORT" \
  dotnet "$HERE/env/src/OpsFeed.Mock/bin/Release/net8.0/OpsFeed.Mock.dll" &
FEED_PID=$!

sleep 2

FEED_URL="http://127.0.0.1:$FEED_PORT" \
ASPNETCORE_URLS="http://127.0.0.1:$APP_PORT" \
  dotnet "$HERE/env/src/OpsDesk/bin/Release/net8.0/OpsDesk.dll" &
APP_PID=$!

cleanup() {
  kill "$APP_PID" "$FEED_PID" 2>/dev/null || true
  wait 2>/dev/null || true
}
trap cleanup EXIT INT TERM

echo "派单台:   http://127.0.0.1:$APP_PORT/"
echo "派单源:   http://127.0.0.1:$FEED_PORT/stats"
echo "跑一轮自动派单：curl -s -X POST http://127.0.0.1:$APP_PORT/api/dispatch/auto"
echo "按 Ctrl-C 结束。"
wait
