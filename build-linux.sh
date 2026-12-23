#!/bin/sh
# Builds the static Linux binary into dist/. Runs in Microsoft's Alpine image, see DEVELOPMENT.md.
set -eu
name=${1:-linux-$(uname -m | sed 's/x86_64/x64/; s/aarch64/arm64/')}
apk add --no-cache bash cmake make openssl-dev openssl-libs-static zlib-dev zlib-static >/dev/null
dotnet publish -c Release -r "linux-musl-${name#linux-}" -p:Version="${2:-0.0.0-dev}" -o dist
