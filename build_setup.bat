@echo off
rem Builds the installer setup\ArabicDictation-Setup.exe from dist\ with Inno Setup 6.
rem Run build.bat first. Inno Setup is only needed on this PC, not on the laptop.
setlocal
cd /d "%~dp0"
set ISCC=%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe
if not exist "%ISCC%" set ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe
if not exist "%ISCC%" ( echo Inno Setup 6 not found: https://jrsoftware.org/isdl.php & exit /b 1 )
if not exist dist\ArabicDictation.exe ( echo Run build.bat first. & exit /b 1 )
if not exist dist\VideoTranscriber.exe ( echo Run build.bat first. & exit /b 1 )
if not exist dist\models\silero_vad.onnx ( echo Voice detector missing: dist\models\silero_vad.onnx & exit /b 1 )
if not exist dist\models\fastconformer-ar\encoder.int8.onnx ( echo Model missing in dist\models\fastconformer-ar & exit /b 1 )
"%ISCC%" /Q installer\ArabicDictation.iss
if errorlevel 1 exit /b 1
echo Built setup\ArabicDictation-Setup.exe
