# nextwin for Android

Companion app of nextwin: scan the QR code that nextwin shows on the PC and back up the photos and videos of the phone
to a folder on the PC. Everything stays in the local network, and nothing on the phone is changed or deleted.

- Only new files are sent, as the original bytes (GPS position included when the permission is given).
- TLS with the certificate pinned by the QR code; the session key is kept in memory only.
- Interrupted files go on where they stopped; every file is checked with SHA-256.
- Runs in the background with the screen off. Android 8.0 or newer, Turkish and English.

The wire format is described in [PROTOCOL.md](PROTOCOL.md).

## Build

JDK 17 and the Android SDK (platform 36) are needed; put the SDK path into `local.properties` or `ANDROID_HOME`.

    gradlew :app:testDebugUnitTest :app:assembleDebug

The APK ends up in `app/build/outputs/apk/debug/app-debug.apk`. `Telefona kur.cmd` installs it on a phone connected by
USB.

## Code

- `core/`: pairing link, frames, connections, queue and transfer. No Android classes; tested on the JVM against a small
  TLS server (`FakePc`).
- `data/`: MediaStore access and the process-wide session.
- `ui/`: Compose screens in the Aurora theme.

To try a pairing link without the camera:

    adb shell am start -a android.intent.action.VIEW -d "'nextwin://pair?v=1&h=...'"
