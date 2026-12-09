; Vigie installer (Inno Setup 6.4 or later).
; Built by build/build-release.ps1, which passes /DAppVersion=... and /DPublishDir=...

#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#ifndef PublishDir
  #define PublishDir "..\artifacts\publish"
#endif

#define PawnIOUrl "https://github.com/namazso/PawnIO.Setup/releases/download/2.2.0/PawnIO_setup.exe"
#define PawnIOSha256 "1f519a22e47187f70a1379a48ca604981c4fcf694f4e65b734aaa74a9fba3032"

[Setup]
AppId={{6F1B8C2E-5D4A-4E7B-9A3C-2B7E1D9F4A60}
AppName=Vigie
AppVersion={#AppVersion}
AppVerName=Vigie {#AppVersion}
AppPublisher=Projet Vigie
AppPublisherURL=https://github.com/ethn924/Vigie
AppSupportURL=https://github.com/ethn924/Vigie/issues
AppUpdatesURL=https://github.com/ethn924/Vigie/releases
DefaultDirName={autopf}\Vigie
DefaultGroupName=Vigie
DisableProgramGroupPage=yes
LicenseFile=..\LICENSE
OutputDir=..\artifacts
OutputBaseFilename=Vigie-Setup-{#AppVersion}
SetupIconFile=..\src\Vigie.App\Assets\vigie.ico
UninstallDisplayIcon={app}\Vigie.exe
UninstallDisplayName=Vigie
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=admin
; The only per-user item is the removal of Vigie's own start entry at uninstall.
UsedUserAreasWarning=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
; force: an open Vigie window is closed for the update instead of cancelling a silent install.
CloseApplications=force
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "fr"; MessagesFile: "compiler:Languages\French.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
fr.PawnIOTask=Installer le pilote PawnIO (températures de la carte mère et du processeur, ventilateurs)
en.PawnIOTask=Install the PawnIO driver (motherboard and CPU temperatures, fans)
fr.SensorsGroup=Capteurs matériels :
en.SensorsGroup=Hardware sensors:
fr.DeleteData=Supprimer aussi vos réglages, votre historique et vos journaux Vigie ?
en.DeleteData=Also delete your Vigie settings, history and logs?
fr.PawnIOFailed=Le pilote PawnIO n'a pas pu être installé. Vigie fonctionne sans lui, avec moins de capteurs.
en.PawnIOFailed=The PawnIO driver could not be installed. Vigie works without it, with fewer sensors.
fr.Downloading=Téléchargement de PawnIO depuis sa page officielle (empreinte SHA-256 vérifiée)…
en.Downloading=Downloading PawnIO from its official release (SHA-256 checked)…

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "pawnio"; Description: "{cm:PawnIOTask}"; GroupDescription: "{cm:SensorsGroup}"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "licenses\*"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\Vigie"; Filename: "{app}\Vigie.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Vigie"; Filename: "{app}\Vigie.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
; Read-only service (LocalSystem): sensors, SMART and boot logs that a standard user cannot read.
Filename: "{sys}\sc.exe"; Parameters: "create VigieService binPath= ""{app}\Vigie.Service.exe"" start= delayed-auto DisplayName= ""Vigie Service"""; Flags: runhidden waituntilterminated; StatusMsg: "Service Vigie…"
Filename: "{sys}\sc.exe"; Parameters: "description VigieService ""Vigie : lecture seule des capteurs matériels, de la santé des disques et des journaux de démarrage. Ne modifie rien."""; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "failure VigieService reset= 86400 actions= restart/60000/restart/60000//"; Flags: runhidden waituntilterminated
Filename: "{sys}\sc.exe"; Parameters: "start VigieService"; Flags: runhidden waituntilterminated
Filename: "{app}\Vigie.exe"; Description: "{cm:LaunchProgram,Vigie}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Registry]
; Vigie's own "start with Windows" entry is set from its Settings (per user), never here: only removed with Vigie.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Vigie"; Flags: uninsdeletevalue dontcreatekey

[UninstallRun]
Filename: "{sys}\sc.exe"; Parameters: "stop VigieService"; Flags: runhidden waituntilterminated; RunOnceId: "StopService"
Filename: "{sys}\timeout.exe"; Parameters: "/t 3 /nobreak"; Flags: runhidden waituntilterminated; RunOnceId: "WaitService"
Filename: "{sys}\sc.exe"; Parameters: "delete VigieService"; Flags: runhidden waituntilterminated; RunOnceId: "DeleteService"

[UninstallDelete]
Type: filesandordirs; Name: "{commonappdata}\Vigie"
Type: dirifempty; Name: "{app}"

[Code]
var
  DownloadPage: TDownloadWizardPage;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), CustomMessage('Downloading'), @OnDownloadProgress);
end;

{ Stop the running service before files are replaced (upgrade). }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\sc.exe'), 'stop VigieService', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(1500);
  Result := '';
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (CurPageID = wpReady) and WizardIsTaskSelected('pawnio') then
  begin
    DownloadPage.Clear;
    DownloadPage.Add('{#PawnIOUrl}', 'PawnIO_setup.exe', '{#PawnIOSha256}');
    DownloadPage.Show;
    try
      try
        DownloadPage.Download;
      except
        { Hash mismatch or network error: Vigie still installs, without PawnIO. }
        MsgBox(CustomMessage('PawnIOFailed') + #13#10 + GetExceptionMessage, mbInformation, MB_OK);
      end;
    finally
      DownloadPage.Hide;
    end;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
  Setup: String;
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('pawnio') then
  begin
    Setup := ExpandConstant('{tmp}\PawnIO_setup.exe');
    if FileExists(Setup) then
    begin
      if not Exec(Setup, '-install', '', SW_SHOW, ewWaitUntilTerminated, Code) or (Code <> 0) then
        MsgBox(CustomMessage('PawnIOFailed'), mbInformation, MB_OK)
      else
      begin
        { The service reads PawnIO at start: restart it so the new sensors appear at once. }
        Exec(ExpandConstant('{sys}\sc.exe'), 'stop VigieService', '', SW_HIDE, ewWaitUntilTerminated, Code);
        Sleep(2000);
        Exec(ExpandConstant('{sys}\sc.exe'), 'start VigieService', '', SW_HIDE, ewWaitUntilTerminated, Code);
      end;
    end;
  end;
end;

{ An upgrade keeps the existing service: "sc create" then fails harmlessly. }

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if (CurUninstallStep = usPostUninstall) and not UninstallSilent then
  begin
    if MsgBox(CustomMessage('DeleteData'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(ExpandConstant('{localappdata}\Vigie'), True, True, True);
  end;
end;
