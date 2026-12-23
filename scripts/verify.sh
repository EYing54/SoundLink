#!/usr/bin/env bash
# Build into a disposable staging directory. The two apps ship independently.
set -euo pipefail
cd "$(dirname "$0")/.."
: "${ANDROID_HOME:?Set ANDROID_HOME to the Android SDK root}"
if [[ -z "${GRADLE_HOME:-}" ]] && command -v gradle >/dev/null; then
    export GRADLE_HOME="$(dirname "$(dirname "$(realpath "$(command -v gradle)")")")"
fi
if [[ -n "${GRADLE_HOME:-}" ]]; then gradle_bin="$GRADLE_HOME/bin/gradle"; else gradle_bin="$PWD/android/gradlew"; fi
staging="$PWD/dist/0.4.1"
mkdir -p "$staging"
desktop="$staging/SoundLink-Windows-x64"
dotnet run --project tests/media -c Release
dotnet run --project tests/desktop -c Release
dotnet run --project tests/volume -c Release
dotnet run --project tests/protocol -c Release
dotnet run --project tests/library -c Release
dotnet run --project tests/spotify -c Release
dotnet run --project tests/youtube -c Release
bash tests/transport/run.sh
dotnet publish windows/SoundLink/SoundLink.csproj -c Release -r win-x64 --self-contained true -o "$desktop"
(cd android && bash "$gradle_bin" :app:testDebugUnitTest :app:assembleDebug :app:lintDebug)
apk=android/app/build/outputs/apk/debug/app-debug.apk
"$ANDROID_HOME/build-tools/35.0.0/apksigner" verify --verbose "$apk"
"$ANDROID_HOME/build-tools/35.0.0/zipalign" -c 4 "$apk"
mkdir -p "$staging/Installers/Android"
cp "$apk" "$staging/Installers/Android/SoundLink-0.4.1-Android-debug.apk"
if [[ -n "${GRADLE_HOME:-}" ]]; then export GRADLE_BIN="$gradle_bin"; fi
bash tests/preview/run.sh "$staging/preview/android"
printf 'Verified builds in %s\n' "$staging"
