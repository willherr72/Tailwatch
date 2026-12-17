#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
output=dist/linux
cargo test --manifest-path agent/Cargo.toml --locked
dotnet test tests/Tailwatch.Tests --nologo
cargo build --manifest-path agent/Cargo.toml --release --locked
dotnet publish viewer/Tailwatch.Linux -c Release -r linux-x64 --self-contained true \
    -o "$output" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
cp "${CARGO_TARGET_DIR:-agent/target}/release/tailwatch-agent" README.md LICENSE scripts/install-linux.sh "$output/"
echo "Run $output/Tailwatch to open the viewer."
