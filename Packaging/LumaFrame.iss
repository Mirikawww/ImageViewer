#ifndef PublishDir
  #error Specify PublishDir with Build-Installer.ps1 or ISCC --define.
#endif
#ifndef AppVersion
  #error Specify AppVersion with Build-Installer.ps1 or ISCC --define.
#endif

#define AppName "图片查看器"
#define AppExe "LumaFrame.exe"
#define AppProgId "LumaFrame.Image.1"
#define ImageType "图像"
#define ClassesRoot "Software\Classes"
#define ApplicationKey ClassesRoot + "\Applications\" + AppExe
#define ProgIdKey ClassesRoot + "\" + AppProgId
#define CapabilitiesKey "Software\LumaFrame\Capabilities"
#define RegisterImageExtension(str Ext) ExtensionEntries(Ext, AppProgId + "." + Ext)
#define ExtensionEntries(str Ext, str ProgId) \
  'Root: HKCU; Subkey: "' + ClassesRoot + '\' + ProgId + '"; ValueType: string; ValueData: "' + ImageType + '"; Flags: uninsdeletekey' + NewLine + \
  'Root: HKCU; Subkey: "' + ClassesRoot + '\' + ProgId + '\Application"; ValueType: string; ValueName: "ApplicationName"; ValueData: "' + AppName + '"' + NewLine + \
  'Root: HKCU; Subkey: "' + ClassesRoot + '\' + ProgId + '\DefaultIcon"; ValueType: string; ValueData: """{app}\FileIcons\' + Ext + '.ico"",0"' + NewLine + \
  'Root: HKCU; Subkey: "' + ClassesRoot + '\' + ProgId + '\shell\open\command"; ValueType: string; ValueData: """{app}\' + AppExe + '"" ""%1"""' + NewLine + \
  'Root: HKCU; Subkey: "' + ClassesRoot + '\.' + Ext + '\OpenWithProgids"; ValueType: none; ValueName: "' + AppProgId + '"; Flags: deletevalue' + NewLine + \
  'Root: HKCU; Subkey: "' + ClassesRoot + '\.' + Ext + '\OpenWithProgids"; ValueType: string; ValueName: "' + ProgId + '"; Flags: uninsdeletevalue' + NewLine + \
  'Root: HKCU; Subkey: "' + ApplicationKey + '\SupportedTypes"; ValueType: string; ValueName: ".' + Ext + '"' + NewLine + \
  'Root: HKCU; Subkey: "' + CapabilitiesKey + '\FileAssociations"; ValueType: string; ValueName: ".' + Ext + '"; ValueData: "' + ProgId + '"'

[Setup]
AppId={{0C5C9FD8-364D-4A38-A932-F806CB23F40C}
AppName={#AppName}
AppVersion={#AppVersion}
DefaultDirName={localappdata}\Programs\LumaFrame
DefaultGroupName={#AppName}
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
MinVersion=10.0.19045
SetupArchitecture=x64
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=ImageViewer-Setup-x64
SetupIconFile=..\LumaFrame.Desktop\Assets\LumaFrame.ico
UninstallDisplayIcon={app}\{#AppExe}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoDescription=图片查看器安装程序
WizardStyle=modern dynamic
ShowLanguageDialog=no
CloseApplications=yes
RestartApplications=no
ChangesAssociations=yes
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "zhcn"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: ignoreversion recursesubdirs
Source: "FileIcons\*.ico"; DestDir: "{app}\FileIcons"; Flags: ignoreversion

[InstallDelete]
Type: files; Name: "{userprograms}\光格.lnk"; Check: IsLegacyViewerShortcut

[Icons]
Name: "{userprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; WorkingDir: "{app}"

[Registry]
Root: HKCU; Subkey: "{#ApplicationKey}"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "{#ApplicationKey}\DefaultIcon"; ValueType: string; ValueData: """{app}\{#AppExe}"",0"
Root: HKCU; Subkey: "{#ApplicationKey}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""
Root: HKCU; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "LumaFrame"; ValueData: "{#CapabilitiesKey}"; Flags: uninsdeletevalue
Root: HKCU; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "查看常见格式的图像"
Root: HKCU; Subkey: "{#CapabilitiesKey}"; ValueType: string; ValueName: "ApplicationIcon"; ValueData: """{app}\{#AppExe}"",0"

; Keep the original ProgID working for existing Windows default-app selections.
Root: HKCU; Subkey: "{#ProgIdKey}"; ValueType: string; ValueData: "{#ImageType}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "{#ProgIdKey}\Application"; ValueType: string; ValueName: "ApplicationName"; ValueData: "{#AppName}"
Root: HKCU; Subkey: "{#ProgIdKey}\DefaultIcon"; ValueType: string; ValueData: """{app}\{#AppExe}"",0"
Root: HKCU; Subkey: "{#ProgIdKey}\shell\open\command"; ValueType: string; ValueData: """{app}\{#AppExe}"" ""%1"""

; Keep in sync with LumaFrame.Core.Imaging.ImageDecoder.Extensions.
#emit RegisterImageExtension("jpg")
#emit RegisterImageExtension("jpeg")
#emit RegisterImageExtension("jpe")
#emit RegisterImageExtension("jfif")
#emit RegisterImageExtension("png")
#emit RegisterImageExtension("apng")
#emit RegisterImageExtension("gif")
#emit RegisterImageExtension("webp")
#emit RegisterImageExtension("avif")
#emit RegisterImageExtension("avifs")
#emit RegisterImageExtension("heic")
#emit RegisterImageExtension("heif")
#emit RegisterImageExtension("heics")
#emit RegisterImageExtension("heifs")
#emit RegisterImageExtension("hif")
#emit RegisterImageExtension("bmp")
#emit RegisterImageExtension("tif")
#emit RegisterImageExtension("tiff")
#emit RegisterImageExtension("ico")
#emit RegisterImageExtension("svg")

[Code]
function IsLegacyViewerShortcut: Boolean;
var
  LegacyLink, ActualTarget: String;
  Shell, Shortcut: Variant;
begin
  Result := False;
  LegacyLink := ExpandConstant('{userprograms}\光格.lnk');
  if not FileExists(LegacyLink) then
    Exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(LegacyLink);
    ActualTarget := Shortcut.TargetPath;
    Result := CompareText(ActualTarget, ExpandConstant('{app}\{#AppExe}')) = 0;
  except
    Log('Could not inspect the previous Start menu shortcut.');
  end;
end;
