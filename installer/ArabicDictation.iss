; Inno Setup script for the Arabic Dictation installer (Arabic, right-to-left wizard).
; Build with build_setup.bat (needs Inno Setup 6 on the build PC only; the laptop needs nothing).
; Output: setup\ArabicDictation-Setup.exe

#define AppName "الكتابة بالصوت"
#define AppExe "ArabicDictation.exe"
#define AppVersion "1.2"

[Setup]
AppId={{8DBB0356-7362-4F08-B5E3-56218843027B}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Arabic Dictation
; Installs for the current user only: no admin password needed, and the app can write its
; settings and word list next to itself (%LOCALAPPDATA%\Programs\ArabicDictation).
PrivilegesRequired=lowest
DefaultDirName={autopf}\ArabicDictation
DisableProgramGroupPage=yes
DisableWelcomePage=no
DisableReadyPage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
WizardStyle=modern
WizardImageFile=wizard.bmp,wizard_2x.bmp
WizardSmallImageFile=wizard_small.bmp,wizard_small_2x.bmp
SetupIconFile=..\src\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName} (Arabic Dictation)
; The running app holds this mutex; Setup asks to close it before replacing files.
AppMutex=ArabicDictation_SingleInstance
CloseApplications=yes
OutputDir=..\setup
OutputBaseFilename=ArabicDictation-Setup
Compression=lzma2/max
SolidCompression=yes
ShowLanguageDialog=no

[Languages]
Name: "ar"; MessagesFile: "compiler:Languages\Arabic.isl"

[Files]
Source: "..\dist\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#AppExe}.config"; DestDir: "{app}"; Flags: ignoreversion
; Fresh settings and word list from src\ (dist\ has this PC's microphone); an update keeps the user's own.
Source: "..\src\settings.txt"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "..\src\words.txt"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "..\dist\sherpa\*"; DestDir: "{app}\sherpa"; Flags: ignoreversion
Source: "..\dist\models\fastconformer-ar\*"; DestDir: "{app}\models\fastconformer-ar"; Flags: ignoreversion

[Icons]
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; Temporary files the app made.
Type: filesandordirs; Name: "{app}\temp"

[InstallDelete]
; Version 1.1 also installed the video transcriber here; it now has its own installer.
Type: files; Name: "{app}\VideoTranscriber.exe"
Type: files; Name: "{app}\VideoTranscriber.exe.config"
Type: files; Name: "{app}\models\silero_vad.onnx"
Type: files; Name: "{autodesktop}\تفريغ الفيديو.lnk"
Type: files; Name: "{autoprograms}\تفريغ الفيديو.lnk"
