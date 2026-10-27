#!/bin/sh
set -eu

repository_dir=$(CDPATH= cd -- "$(dirname -- "$0")/.." && pwd)
if [ "$#" -eq 0 ]; then
    set -- osx-arm64 win-x64
fi

publish_runtime() {
    runtime_id=$1
    case "$runtime_id" in
        osx-arm64|osx-x64|win-x64) ;;
        *) echo "Unsupported runtime: $runtime_id" >&2; exit 1 ;;
    esac
    output_dir="$repository_dir/artifacts/$runtime_id"
    compatibility_dir="$repository_dir/src/ClaudeLocalSessionSync/bin/Release/net8.0/$runtime_id/publish"
    set -- dotnet publish "$repository_dir/src/ClaudeLocalSessionSync" \
        -c Release -r "$runtime_id" --self-contained true \
        -p:PublishSingleFile=true -o "$output_dir"
    if [ -n "${CLAUDE_SYNC_PACKAGE_SOURCE:-}" ]; then
        set -- "$@" --source "$CLAUDE_SYNC_PACKAGE_SOURCE" -p:NuGetAudit=false
    fi
    if [ -n "${CLAUDE_SYNC_RUNTIME_VERSION:-}" ]; then
        set -- "$@" "-p:RuntimeFrameworkVersion=$CLAUDE_SYNC_RUNTIME_VERSION"
    fi
    "$@"
    mkdir -p "$compatibility_dir"
    cp -R "$output_dir/." "$compatibility_dir/"
    echo "Published and refreshed compatibility directory: $runtime_id"
}

for requested_runtime in "$@"; do
    publish_runtime "$requested_runtime"
done
