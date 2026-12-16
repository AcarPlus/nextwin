@echo off
chcp 65001 >nul
rem Hazir debug APK'yi USB ile bagli telefona kurar ve acar (APK yoksa once derler).
rem Yalniz USB cihaza gider (-d); Wi-Fi uzerinden bagli cihazlara dokunmaz.
cd /d "%~dp0"
set "SDK=%LOCALAPPDATA%\Android\Sdk"
set "ADB=%SDK%\platform-tools\adb.exe"
set "APK=app\build\outputs\apk\debug\app-debug.apk"
if not exist "%ADB%" (echo adb bulunamadi: %ADB% & pause & exit /b 1)
if not defined JAVA_HOME set "JAVA_HOME=%~dp0..\..\perde-launcher\_tools\jdk\jdk-17.0.21.1+2"
if not defined ANDROID_HOME set "ANDROID_HOME=%SDK%"
if not exist "%APK%" (
  echo APK yok, once derleniyor...
  call gradlew.bat :app:assembleDebug -q --max-workers=4
  if errorlevel 1 (echo Derleme hatasi. & pause & exit /b 1)
)
echo Telefon bekleniyor (USB)... Telefonda "USB hata ayiklamasina izin ver" cikarsa Izin ver'e bas.
"%ADB%" -d wait-for-device
echo Kuruluyor...
"%ADB%" -d install -r "%APK%"
if errorlevel 1 (
  echo Kurulamadi. USB hata ayiklama, "USB ile yukle" ve "USB hata ayiklama ^(Guvenlik ayarlari^)" acik mi?
  pause & exit /b 1
)
"%ADB%" -d shell am start -n com.acarplus.nextwin/.MainActivity >nul
echo Tamam, uygulama acildi.
timeout /t 4 >nul
