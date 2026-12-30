; TgDisk o'rnatuvchisi (Inno Setup 6). Yig'ish: build/make-installer.ps1 -Version X.Y.Z
; Nima qiladi: TgDisk.exe ni foydalanuvchi papkasiga qo'yadi (administrator SHART EMAS — ma'lumotlar TgDisk-data papkasi .exe yonida saqlanadi),
; WinFsp (disk drayveri) o'rnatilmagan bo'lsa unga bir martalik UAC bilan o'rnatadi. .NET alohida kerak emas (ilova o'zida olib yuradi).
#ifndef Version
  #define Version "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "..\artifacts\portable-win-x64"
#endif
#ifndef WinFspMsi
  #define WinFspMsi "..\artifacts\winfsp.msi"
#endif
#ifndef OutDir
  #define OutDir "..\artifacts"
#endif

[Setup]
AppId={{6F0B8A52-3C1D-4B7E-9A64-7D2E5C1F8B30}
AppName=TgDisk
AppVersion={#Version}
AppVerName=TgDisk {#Version}
AppPublisher=TgDisk
DefaultDirName={localappdata}\Programs\TgDisk
DefaultGroupName=TgDisk
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir={#OutDir}
OutputBaseFilename=TgDisk-Setup-{#Version}
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UninstallDisplayIcon={app}\TgDisk.exe
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#Version}

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
en.WinFspStatus=Installing WinFsp (disk driver)...
ru.WinFspStatus=Установка WinFsp (драйвер диска)...
en.DesktopIcon=Create a desktop shortcut
ru.DesktopIcon=Создать ярлык на рабочем столе
en.LaunchApp=Launch TgDisk
ru.LaunchApp=Запустить TgDisk
en.ImportTitle=Existing TgDisk data found
ru.ImportTitle=Найдены данные TgDisk
en.ImportDesc=Copy your sign-in and settings from the old portable TgDisk?
ru.ImportDesc=Перенести вход и настройки из прежней переносной версии TgDisk?
en.ImportLabel=Folder that contains "TgDisk-data" (clear the field to skip). It is COPIED; the old folder stays. Close the old TgDisk first and do not run both at once.
ru.ImportLabel=Папка, где лежит "TgDisk-data" (очистите поле, чтобы пропустить). Данные КОПИРУЮТСЯ, старая папка остаётся. Закройте старый TgDisk и не запускайте обе версии одновременно.
en.ImportBad=This folder has no TgDisk-data\vault.bin. Choose the folder that contains TgDisk-data, or clear the field.
ru.ImportBad=В этой папке нет TgDisk-data\vault.bin. Выберите папку, где лежит TgDisk-data, или очистите поле.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\TgDisk.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#WinFspMsi}"; DestDir: "{tmp}"; DestName: "winfsp.msi"; Flags: deleteafterinstall; Check: NeedsWinFsp

[Icons]
Name: "{group}\TgDisk"; Filename: "{app}\TgDisk.exe"
Name: "{autodesktop}\TgDisk"; Filename: "{app}\TgDisk.exe"; Tasks: desktopicon

[Run]
; WinFsp: faqat o'rnatilmagan bo'lsa; faqat shu qadam UAC (administrator) so'raydi
Filename: "{sys}\msiexec.exe"; Parameters: "/i ""{tmp}\winfsp.msi"" /qb /norestart"; StatusMsg: "{cm:WinFspStatus}"; Verb: "runas"; Flags: shellexec waituntilterminated; Check: NeedsWinFsp
Filename: "{app}\TgDisk.exe"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

; O'chirishda TgDisk-data (sessiya, sozlama, kesh, navbat) VA WinFsp QOLDIRILADI: foydalanuvchi ma'lumoti. Kerak bo'lsa qo'lda o'chiriladi.

[Code]
var
  ImportPage: TInputDirWizardPage;
  Candidate: String;

function HasData(const Dir: String): Boolean;
begin
  Result := FileExists(AddBackslash(Dir) + 'TgDisk-data\vault.bin');
end;

// Papkaning o'zi yoki bevosita ichki papkalaridan birida TgDisk-data\vault.bin bormi
function ScanFolder(const Root: String): String;
var
  FR: TFindRec;
begin
  Result := '';
  if not DirExists(Root) then Exit;
  if HasData(Root) then begin Result := Root; Exit; end;
  if FindFirst(AddBackslash(Root) + '*', FR) then
  begin
    try
      repeat
        if ((FR.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and (FR.Name <> '.') and (FR.Name <> '..') then
          if HasData(AddBackslash(Root) + FR.Name) then
          begin
            Result := AddBackslash(Root) + FR.Name;
            Break;
          end;
      until not FindNext(FR);
    finally
      FindClose(FR);
    end;
  end;
end;

function DetectOld: String;
var
  Roots: array[0..6] of String;
  I: Integer;
begin
  Roots[0] := 'C:\';
  Roots[1] := 'D:\';
  Roots[2] := 'E:\';
  Roots[3] := ExpandConstant('{userdesktop}');
  Roots[4] := ExpandConstant('{userdocs}');
  Roots[5] := ExpandConstant('{%USERPROFILE}') + '\Downloads';
  Roots[6] := ExpandConstant('{localappdata}') + '\TgDisk';
  Result := '';
  for I := 0 to 6 do
  begin
    Result := ScanFolder(Roots[I]);
    if Result <> '' then Exit;
  end;
end;

procedure InitializeWizard;
begin
  Candidate := DetectOld;
  ImportPage := CreateInputDirPage(wpSelectDir, CustomMessage('ImportTitle'), CustomMessage('ImportDesc'), CustomMessage('ImportLabel'), False, '');
  ImportPage.Add('');
  ImportPage.Values[0] := Candidate;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := False;
  if (ImportPage <> nil) and (PageID = ImportPage.ID) then
    Result := (Candidate = '') or HasData(WizardDirValue);
end;

function NextButtonClick(CurPageID: Integer): Boolean;
begin
  Result := True;
  if (ImportPage <> nil) and (CurPageID = ImportPage.ID) then
    if (Trim(ImportPage.Values[0]) <> '') and (not HasData(ImportPage.Values[0])) then
    begin
      MsgBox(CustomMessage('ImportBad'), mbError, MB_OK);
      Result := False;
    end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Src, Dst: String;
  Code: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    if (ImportPage <> nil) and (Trim(ImportPage.Values[0]) <> '') and HasData(ImportPage.Values[0]) and not HasData(ExpandConstant('{app}')) then
    begin
      Src := RemoveBackslash(ImportPage.Values[0]) + '\TgDisk-data';
      Dst := ExpandConstant('{app}') + '\TgDisk-data';
      Exec(ExpandConstant('{cmd}'), '/C xcopy "' + Src + '" "' + Dst + '\" /E /I /Y /Q', '', SW_HIDE, ewWaitUntilTerminated, Code);
    end;
  end;
end;

function NeedsWinFsp: Boolean;
var
  Dir: String;
begin
  Result := True;
  if RegQueryStringValue(HKLM64, 'SOFTWARE\WOW6432Node\WinFsp', 'InstallDir', Dir) then
    if FileExists(AddBackslash(Dir) + 'bin\winfsp-x64.dll') then
      Result := False;
end;
