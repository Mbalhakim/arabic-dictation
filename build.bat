@echo off
rem Builds ArabicDictation.exe (microphone dictation) and VideoTranscriber.exe (video/audio files)
rem with the C# compiler that ships with Windows (.NET 3.5).
rem   src\Shared\     code both programs use (settings, speech engine, voice detector, dialogs, look)
rem   src\Dictation\  ArabicDictation.exe only
rem   src\Video\      VideoTranscriber.exe only
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v3.5\csc.exe
if not exist "%CSC%" (
  echo .NET 3.5 compiler not found at %CSC%
  exit /b 1
)
if not exist dist mkdir dist
set REFS=/r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll
set ICON=
if exist src\app.ico set ICON=/win32icon:src\app.ico
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 %ICON% ^
  /out:dist\ArabicDictation.exe %REFS% src\Dictation\*.cs src\Shared\*.cs
if errorlevel 1 exit /b 1
set VICON=
if exist src\video.ico set VICON=/win32icon:src\video.ico
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 %VICON% ^
  /out:dist\VideoTranscriber.exe %REFS% src\Video\*.cs src\Shared\*.cs
if errorlevel 1 exit /b 1
copy /y src\app.config dist\ArabicDictation.exe.config >nul
copy /y src\app.config dist\VideoTranscriber.exe.config >nul
if not exist dist\settings.txt copy /y src\settings.txt dist\settings.txt >nul
if not exist dist\words.txt copy /y src\words.txt dist\words.txt >nul
echo Built dist\ArabicDictation.exe and dist\VideoTranscriber.exe
