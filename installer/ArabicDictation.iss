; Inno Setup script for the Arabic Dictation installer (Arabic, right-to-left wizard).
; Build with build_setup.bat (needs Inno Setup 6 on the build PC only; the laptop needs nothing).
; Output: setup\ArabicDictation-Setup.exe

#define AppName "الكتابة بالصوت"
#define AppExe "ArabicDictation.exe"
#define AppVersion "1.1"
; Second program in the same install: transcribes video/audio files (shares sherpa\ and models\).
#define VideoName "تفريغ الفيديو"
#define VideoExe "VideoTranscriber.exe"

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
; The running apps hold these mutexes; Setup asks to close them before replacing files.
AppMutex=ArabicDictation_SingleInstance,ArabicVideoTranscriber_SingleInstance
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
Source: "..\dist\{#VideoExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\dist\{#VideoExe}.config"; DestDir: "{app}"; Flags: ignoreversion
; Fresh settings and word list from src\ (dist\ has this PC's microphone); an update keeps the user's own.
Source: "..\src\settings.txt"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "..\src\words.txt"; DestDir: "{app}"; Flags: onlyifdoesntexist
Source: "..\dist\sherpa\*"; DestDir: "{app}\sherpa"; Flags: ignoreversion
Source: "..\dist\models\fastconformer-ar\*"; DestDir: "{app}\models\fastconformer-ar"; Flags: ignoreversion
; Silero voice detector, used by the video transcriber to cut speech at pauses (0.6 MB)
Source: "..\dist\models\silero_vad.onnx"; DestDir: "{app}\models"; Flags: ignoreversion

[Icons]
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"
Name: "{autodesktop}\{#VideoName}"; Filename: "{app}\{#VideoExe}"; WorkingDir: "{app}"
Name: "{autoprograms}\{#VideoName}"; Filename: "{app}\{#VideoExe}"; WorkingDir: "{app}"

[Run]
Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#VideoExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchProgram,{#VideoName}}"; Flags: nowait postinstall skipifsilent unchecked

[UninstallDelete]
; Temporary files the apps made.
Type: filesandordirs; Name: "{app}\temp"
