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
function NeedsWinFsp: Boolean;
var
  Dir: String;
begin
  Result := True;
  if RegQueryStringValue(HKLM64, 'SOFTWARE\WOW6432Node\WinFsp', 'InstallDir', Dir) then
    if FileExists(AddBackslash(Dir) + 'bin\winfsp-x64.dll') then
      Result := False;
end;
