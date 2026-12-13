#!/usr/bin/env bash
# Builds Marked One GPS and publishes the standalone executable into dist/.
# Requires the .NET 10 SDK (https://dotnet.microsoft.com/download/dotnet/10.0).
set -euo pipefail
DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if ! command -v dotnet >/dev/null 2>&1; then
    echo "The .NET 10 SDK is required: https://dotnet.microsoft.com/download/dotnet/10.0" >&2
    echo "(or install it into ~/.dotnet and add it to your PATH)" >&2
    exit 1
fi

dotnet publish "$DIR/StalkerGPS.Linux/MarkedOneGPS.csproj" \
    -c Release -r linux-x64 --self-contained true \
    -p:PublishSingleFile=true \
    -o "$DIR/dist"

echo
echo "Published executable: $DIR/dist/marked-one-gps"
echo "Run it with:          $DIR/marked-one-gps.sh"
