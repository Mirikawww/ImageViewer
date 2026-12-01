#Requires -Version 7.0
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $OutputDir,
    [string] $WixPath = 'wix'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path $PSScriptRoot -Parent
$payload = (Resolve-Path -LiteralPath $PublishDir).Path
$exe = Get-Item -LiteralPath (Join-Path $payload 'LumaFrame.exe')
$version = [regex]::Match($exe.VersionInfo.ProductVersion, '^\d+\.\d+\.\d+(?=$|\+)').Value
if (!$version) { throw 'The publish directory must contain a versioned LumaFrame.exe.' }
$architecture = [IO.File]::OpenRead($exe.FullName)
try {
    $reader = [IO.BinaryReader]::new($architecture)
    $architecture.Position = 0x3C
    $architecture.Position = $reader.ReadInt32()
    if ($reader.ReadUInt32() -ne 0x4550 -or $reader.ReadUInt16() -ne 0x8664) {
        throw 'The MSI requires the win-x64 publish directory.'
    }
} finally { $architecture.Dispose() }

$installerScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'LumaFrame.iss') -Raw
$extensions = @([regex]::Matches($installerScript, '(?m)^#emit RegisterImageExtension\("([a-z]+)"\)') |
    ForEach-Object { $_.Groups[1].Value })
if (!$extensions -or $extensions.Count -ne @($extensions | Sort-Object -Unique).Count) {
    throw 'Invalid file-association list.'
}
$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir)
[void][IO.Directory]::CreateDirectory($output)
$stage = Join-Path $output ('.msi-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)
$fragment = Join-Path $stage 'Payload.wxs'
$rtf = Join-Path $stage 'License.rtf'
$license = (Get-Content -LiteralPath (Join-Path $root 'LICENSE') -Raw).Trim() -replace '\r?\n', "\par`n"
'{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs20 ' + $license + '}' |
    Set-Content -LiteralPath $rtf -Encoding ascii

$namespace = 'http://wixtoolset.org/schemas/v4/wxs'
$settings = [Xml.XmlWriterSettings]::new()
$settings.Indent = $true
$writer = [Xml.XmlWriter]::Create($fragment, $settings)
function Start-Element($Name, [System.Collections.IDictionary] $Attributes = @{}) {
    $writer.WriteStartElement($Name, $namespace)
    foreach ($entry in $Attributes.GetEnumerator()) { $writer.WriteAttributeString($entry.Key, $entry.Value) }
}
function Write-Element($Name, [System.Collections.IDictionary] $Attributes) {
    Start-Element $Name $Attributes
    $writer.WriteEndElement()
}
function Write-RegistryValue($Key, $Value, $Name, [switch] $KeyPath) {
    $attributes = [ordered]@{ Root = 'HKCU'; Key = $Key; Type = 'string'; Value = $Value }
    if ($Name) { $attributes.Name = $Name }
    if ($KeyPath) { $attributes.KeyPath = 'yes' }
    Write-Element 'RegistryValue' $attributes
}

try {
    Start-Element 'Wix'
    Start-Element 'Fragment'
    Start-Element 'ComponentGroup' @{ Id = 'ViewerFiles' }
    $directories = [ordered]@{
        INSTALLFOLDER = @(Get-ChildItem -LiteralPath $payload -File | Where-Object Extension -NE '.pdb')
        NoticesFolder = @(Get-ChildItem -LiteralPath (Join-Path $payload 'ThirdParty') -File)
        FileIconsFolder = @($extensions | ForEach-Object {
            Get-Item -LiteralPath (Join-Path $PSScriptRoot "FileIcons/$_.ico")
        })
    }
    $componentGuids = @{
        INSTALLFOLDER = 'A8445E11-B0F0-40B3-9DD1-A6F8F4975CFD'
        NoticesFolder = 'B934FFF1-D6FD-47E1-AC7D-9D40D0BBE5FD'
        FileIconsFolder = 'AFC1808B-CF6C-44FB-A791-83874498FFDB'
    }
    foreach ($directory in $directories.Keys) {
        Start-Element 'Component' @{ Id = "Files_$directory"; Directory = $directory; Guid = $componentGuids[$directory] }
        Write-RegistryValue 'Software\LumaFrame\Installer' '1' $directory -KeyPath
        Write-Element 'RemoveFolder' @{ Id = "Remove_$directory"; On = 'uninstall' }
        foreach ($file in $directories[$directory]) {
            $attributes = @{ Source = $file.FullName }
            if ($file.FullName -eq $exe.FullName) { $attributes.Id = 'ViewerExe' }
            Write-Element 'File' $attributes
        }
        $writer.WriteEndElement()
    }
    $writer.WriteEndElement()

    Start-Element 'Component' @{ Id = 'ViewerAssociations'; Directory = 'INSTALLFOLDER'; Guid = '*' }
    $classes = 'Software\Classes'
    $applicationKey = "$classes\Applications\LumaFrame.exe"
    $capabilities = 'Software\LumaFrame\Capabilities'
    $openCommand = '"[#ViewerExe]" "%1"'
    Write-RegistryValue 'Software\RegisteredApplications' $capabilities 'LumaFrame' -KeyPath
    Write-RegistryValue $capabilities '图片查看器' 'ApplicationName'
    Write-RegistryValue $capabilities '查看常见格式的图像' 'ApplicationDescription'
    Write-RegistryValue $capabilities '"[#ViewerExe]",0' 'ApplicationIcon'
    Write-RegistryValue $applicationKey '图片查看器' 'FriendlyAppName'
    Write-RegistryValue "$applicationKey\DefaultIcon" '"[#ViewerExe]",0'
    Write-RegistryValue "$applicationKey\shell\open\command" $openCommand
    # Keep the shared ProgID functional for associations selected before version 1.0.3.
    foreach ($extension in (@('') + $extensions)) {
        $id = 'LumaFrame.Image.1'
        $icon = '"[#ViewerExe]",0'
        if ($extension) {
            $id += ".$extension"
            $icon = '"[FileIconsFolder]{0}.ico",0' -f $extension
            Write-RegistryValue "$capabilities\FileAssociations" $id ".$extension"
            Write-RegistryValue "$applicationKey\SupportedTypes" '' ".$extension"
            Write-RegistryValue "$classes\.$extension\OpenWithProgids" '' $id
        }
        $progIdKey = "$classes\$id"
        Write-RegistryValue $progIdKey '图像'
        Write-RegistryValue "$progIdKey\Application" '图片查看器' 'ApplicationName'
        Write-RegistryValue "$progIdKey\DefaultIcon" $icon
        Write-RegistryValue "$progIdKey\shell\open\command" $openCommand
    }
    $writer.WriteEndElement()
    $writer.WriteEndElement()
    $writer.WriteEndElement()
} finally { $writer.Dispose() }

$installer = Join-Path $output 'ImageViewer-Setup-x64.msi'
& $WixPath build -arch x64 -culture zh-cn -ext WixToolset.UI.wixext/5.0.2 -pdbtype none `
    -d "AppVersion=$version" -d "LicenseRtf=$rtf" `
    -d ('AppIcon=' + (Join-Path $root 'LumaFrame.Desktop/Assets/LumaFrame.ico')) `
    -out $installer (Join-Path $PSScriptRoot 'LumaFrame.wxs') $fragment | Out-Host
if ($LASTEXITCODE -ne 0) { throw "WiX build failed (exit code $LASTEXITCODE). See $stage." }
Remove-Item -LiteralPath $fragment, $rtf
[IO.Directory]::Delete($stage)
Get-Item -LiteralPath $installer
