#!/usr/bin/env bash
# Bash, JDK 17 and Android SDK 35. The app and its dependencies are left untouched.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
src="$root/android"
output=${1:-"$src/build/preview"}
mkdir -p "$output" "$src/build"
export SOUNDLINK_PREVIEW_DIR="$(cd "$output" && pwd)"
work=$(mktemp -d "$src/build/ui-test.XXXXXX")/android
mkdir -p "$work/app/src/test/java/com/soundlink"
cp "$root/LICENSE" "$work/../LICENSE"
cp "$src/"{settings.gradle.kts,build.gradle.kts,gradle.properties} "$work/"
cp "$src/app/build.gradle.kts" "$work/app/"
cp -R "$src/app/src/main" "$work/app/src/"
cp "$root"/tests/preview/*.kt "$work/app/src/test/java/com/soundlink/"
cat >> "$work/app/build.gradle.kts" <<'KOTLIN'

android {
    testOptions.unitTests.isIncludeAndroidResources = true
    testOptions.unitTests.all {
        // Each screen density gets a fresh Compose frame clock and preferences.
        it.forkEvery = 1L
        it.maxHeapSize = "2g"
        it.systemProperty("robolectric.dependency.repo.url", "https://repo.maven.apache.org/maven2")
        it.systemProperty("preview.out", System.getenv("SOUNDLINK_PREVIEW_DIR"))
    }
}
dependencies {
    testImplementation("org.robolectric:robolectric:4.14.1")
}
KOTLIN
cd "$work"
echo "Isolated Android test project in $work"
if [[ -n "${GRADLE_BIN:-}" ]]; then
    "$GRADLE_BIN" --console plain :app:testDebugUnitTest
else
    bash "$src/gradlew" --console plain :app:testDebugUnitTest
fi
echo "Robolectric previews saved in $SOUNDLINK_PREVIEW_DIR"
