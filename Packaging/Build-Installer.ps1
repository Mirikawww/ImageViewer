#Requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $PublishDir,
    [Parameter(Mandatory)] [string] $OutputDir,
    [string] $IsccPath,
    [string] $Version
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-Amd64Executable([string] $Path) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $reader = [IO.BinaryReader]::new($stream)
        if ($stream.Length -ge 64 -and $reader.ReadUInt16() -eq 0x5A4D) {
            $stream.Position = 0x3C
            $offset = $reader.ReadInt32()
            if ($offset -ge 64 -and $offset -le $stream.Length - 26) {
                $stream.Position = $offset
                if ($reader.ReadUInt32() -eq 0x4550 -and $reader.ReadUInt16() -eq 0x8664) {
                    $stream.Position = $offset + 22
                    $characteristics = $reader.ReadUInt16()
                    $optionalMagic = $reader.ReadUInt16()
                    if (($characteristics -band 0x2002) -eq 0x0002 -and $optionalMagic -eq 0x20B) { return }
                }
            }
        }
        throw "Expected a Windows AMD64 executable: $Path"
    }
    finally { $stream.Dispose() }
}

$publish = (Get-Item -LiteralPath $PublishDir)
if ($publish -isnot [IO.DirectoryInfo]) { throw 'PublishDir must be a directory.' }
$payload = $publish.FullName.TrimEnd('\', '/')
$exe = Join-Path $payload 'LumaFrame.exe'
if (-not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw "Missing published executable: $exe" }
Assert-Amd64Executable $exe

if (-not $Version) {
    $versionInfo = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $Version = [regex]::Match([string]$versionInfo.ProductVersion, '^[0-9]+(?:\.[0-9]+){1,3}(?=$|[+-])').Value
    if (-not $Version) {
        throw 'Could not read the app version from LumaFrame.exe. Supply -Version explicitly.'
    }
}
if ($Version -notmatch '^[0-9]{1,5}(\.[0-9]{1,5}){1,3}$' -or @($Version.Split('.') | Where-Object { [int]$_ -gt 65535 }).Count) {
    throw 'Version requires two to four numeric components, each at most 65535.'
}

if (-not $IsccPath) {
    $command = Get-Command ISCC.exe -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($command) { $IsccPath = $command.Source }
    else {
        $programRoots = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, (Join-Path $env:LOCALAPPDATA 'Programs'))
        foreach ($root in $programRoots) {
            if (-not $root) { continue }
            $candidate = Join-Path $root 'Inno Setup 7\ISCC.exe'
            if (Test-Path -LiteralPath $candidate -PathType Leaf) { $IsccPath = $candidate; break }
        }
    }
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath -PathType Leaf)) {
    throw 'Inno Setup 7.1.1 ISCC.exe was not found. Supply -IsccPath with the compiler path.'
}
$compiler = (Get-Item -LiteralPath $IsccPath).FullName

$output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDir).TrimEnd('\', '/')
if ($output.Equals($payload, [StringComparison]::OrdinalIgnoreCase) -or
    $output.StartsWith($payload + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'OutputDir must be outside the publish directory.'
}
[void][IO.Directory]::CreateDirectory($output)

$definition = Join-Path $PSScriptRoot 'LumaFrame.iss'
& $compiler --quiet-progress --no-ide-signtools "--output-dir=$output" "--define=PublishDir=$payload" "--define=AppVersion=$Version" $definition | Out-Host
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed (exit code $LASTEXITCODE)." }
$installer = Join-Path $output 'ImageViewer-Setup-x64.exe'
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "Compiler did not produce $installer" }
Assert-Amd64Executable $installer
Get-Item -LiteralPath $installer
