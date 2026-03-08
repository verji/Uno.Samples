#!/bin/bash
# VXChat WASM dev server manager
# Usage: ./vxchat-server.sh start|stop|restart|status

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
PROJECT="$SCRIPT_DIR/src/VXChat/VXChat.csproj"
SRC_DIR="$SCRIPT_DIR/src/VXChat"
PIDFILE="$SCRIPT_DIR/.vxchat-server.pid"
LOGFILE="$SCRIPT_DIR/.vxchat-server.log"

do_build() {
    echo "Building..."
    cd "$SCRIPT_DIR/src" || exit 1
    dotnet build "$PROJECT" -f net9.0-browserwasm -p:TargetFrameworks=net9.0-browserwasm 2>&1 | tail -5
    if [ $? -ne 0 ]; then
        echo "Build failed"
        return 1
    fi

    # Copy matrix-sdk to dist
    DIST=$(ls -d "$SRC_DIR/bin/Debug/net9.0-browserwasm/dist/package_"* 2>/dev/null | head -1)
    if [ -n "$DIST" ]; then
        cp -r "$SRC_DIR/Platforms/WebAssembly/wwwroot/matrix-sdk/" "$DIST/"
        echo "Copied matrix-sdk to $DIST"
    fi
}

do_start() {
    if [ -f "$PIDFILE" ]; then
        local pid=$(cat "$PIDFILE")
        if kill -0 "$pid" 2>/dev/null; then
            echo "VXChat server already running (PID $pid)"
            return 0
        fi
        rm -f "$PIDFILE"
    fi

    do_build || return 1

    echo "Starting VXChat WASM server..."
    cd "$SCRIPT_DIR/src" || exit 1
    ASPNETCORE_URLS=http://localhost:5000 dotnet run --project "$PROJECT" -f net9.0-browserwasm -p:TargetFrameworks=net9.0-browserwasm --no-build > "$LOGFILE" 2>&1 &
    local pid=$!
    echo "$pid" > "$PIDFILE"
    echo "Started VXChat server (PID $pid)"
    echo "Log: $LOGFILE"

    # Wait for server to be ready
    for i in $(seq 1 30); do
        if curl -s -o /dev/null -w "" http://localhost:5000/ 2>/dev/null; then
            echo "Server ready at http://localhost:5000/"
            return 0
        fi
        sleep 1
    done
    echo "Warning: server may not be ready yet, check log"
}

do_stop() {
    if [ ! -f "$PIDFILE" ]; then
        echo "No PID file found"
        return 0
    fi

    local pid=$(cat "$PIDFILE")
    if kill -0 "$pid" 2>/dev/null; then
        echo "Stopping VXChat server (PID $pid)..."
        kill "$pid"
        # Wait for graceful shutdown
        for i in $(seq 1 10); do
            if ! kill -0 "$pid" 2>/dev/null; then
                break
            fi
            sleep 1
        done
        if kill -0 "$pid" 2>/dev/null; then
            echo "Force killing..."
            kill -9 "$pid"
        fi
        echo "Stopped"
    else
        echo "Process $pid not running"
    fi
    rm -f "$PIDFILE"
}

do_status() {
    if [ -f "$PIDFILE" ]; then
        local pid=$(cat "$PIDFILE")
        if kill -0 "$pid" 2>/dev/null; then
            echo "VXChat server running (PID $pid)"
            return 0
        else
            echo "PID file exists but process $pid not running"
            rm -f "$PIDFILE"
            return 1
        fi
    else
        echo "VXChat server not running"
        return 1
    fi
}

case "${1:-}" in
    start)   do_start ;;
    stop)    do_stop ;;
    restart) do_stop; do_start ;;
    status)  do_status ;;
    *)       echo "Usage: $0 {start|stop|restart|status}" ;;
esac
