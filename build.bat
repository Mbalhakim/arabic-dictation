@echo off
rem Builds ArabicDictation.exe with the C# compiler that ships with Windows (.NET 3.5).
rem   src\Dictation\  the window, microphone, splitting at pauses, typing into Word
rem   src\Shared\     settings, word list, speech engine (FastConformer), dialogs, look
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework\v3.5\csc.exe
if not exist "%CSC%" (
  echo .NET 3.5 compiler not found at %CSC%
  exit /b 1
)
if not exist dist mkdir dist
set ICON=
if exist src\app.ico set ICON=/win32icon:src\app.ico
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 %ICON% ^
  /out:dist\ArabicDictation.exe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  src\Dictation\*.cs src\Shared\*.cs
if errorlevel 1 exit /b 1
copy /y src\app.config dist\ArabicDictation.exe.config >nul
if not exist dist\settings.txt copy /y src\settings.txt dist\settings.txt >nul
if not exist dist\words.txt copy /y src\words.txt dist\words.txt >nul
echo Built dist\ArabicDictation.exe
