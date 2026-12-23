#!/usr/bin/env bash
# Linux / WSL: .NET 10, JDK 17+, Android SDK 35, curl and kotlinc or GRADLE_HOME (8.11.1).
set -euo pipefail
cd "$(dirname "$0")"
deps="$PWD/bin/jvm"
mkdir -p "$deps"
classpath=""
fetch() {
    local target="$deps/${1##*/}"
    if [[ ! -f "$target" ]]; then
        curl -fsSL --retry 2 "https://repo.maven.apache.org/maven2/$1" -o "$target"
    fi
    printf '%s  %s\n' "$2" "$target" | sha256sum --check --status
    classpath="${classpath:+$classpath:}$target"
}
fetch org/bouncycastle/bcprov-jdk18on/1.87/bcprov-jdk18on-1.87.jar 12d2d3dd82a9ec15e92ec7c7943ee64f6097c6dc12c07e984f1693b77565b9aa
fetch com/squareup/okhttp3/okhttp/4.12.0/okhttp-4.12.0.jar b1050081b14bb7a3a7e55a4d3ef01b5dcfabc453b4573a4fc019767191d5f4e0
fetch com/squareup/okio/okio-jvm/3.6.0/okio-jvm-3.6.0.jar 67543f0736fc422ae927ed0e504b98bc5e269fda0d3500579337cb713da28412
fetch org/json/json/20240303/json-20240303.jar 3cf6cd6892e32e2b4c1c39e0f52f5248a2f5b37646fdfbb79a66b46b618414ed

dotnet build Probe.csproj -c Release
src=../../android/app/src/main/java/com/soundlink/transport
sdk="${ANDROID_HOME:?Set ANDROID_HOME to Android SDK}/platforms/android-35/android.jar"
sources=("$src/Handshake.kt" "$src/LinkSocket.kt" "$src/../MediaProtocol.kt" JvmImage.kt Probe.kt)
if command -v kotlinc >/dev/null; then
    kotlinc -classpath "$classpath:$sdk" -include-runtime -d "$deps/probe.jar" "${sources[@]}"
else
    lib="${GRADLE_HOME:?Set GRADLE_HOME to the Gradle installation}/lib"
    classpath="$classpath:$lib/kotlin-stdlib-2.0.20.jar"
    java -cp "$lib/*" org.jetbrains.kotlin.cli.jvm.K2JVMCompiler -no-stdlib -no-reflect \
        -classpath "$classpath:$sdk" -d "$deps/probe.jar" "${sources[@]}"
fi
probe=(java -cp "$deps/probe.jar:$classpath" com.soundlink.transport.ProbeKt dotnet bin/Release/net10.0/Probe.dll)
"${probe[@]}"
SOUNDLINK_TEST_PIN_LIMITS=1 "${probe[@]}"
