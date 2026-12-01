#Requires -Version 7.0
[CmdletBinding()]
param(
    [string] $ArtifactDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts')
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$artifact = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArtifactDirectory)
$publishRoot = Join-Path $artifact 'publish'
$publish = Join-Path $publishRoot 'win-x64'
$archive = Join-Path $artifact 'ImageViewer-Portable-x64.zip'
$project = Join-Path $repo 'LumaFrame.Desktop/LumaFrame.Desktop.csproj'
$stage = Join-Path $publishRoot ('win-x64-' + [Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($stage)

try {
    dotnet publish $project -c Release -r win-x64 --self-contained true `
        -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false `
        -p:DebugType=None -p:DebugSymbols=false --nologo -o $stage
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish exited with code $LASTEXITCODE." }
    foreach ($symbol in Get-ChildItem -LiteralPath $stage -File -Recurse -Filter '*.pdb') {
        Remove-Item -LiteralPath $symbol.FullName
    }
    Copy-Item -LiteralPath (Join-Path $repo 'ThirdParty') -Destination $stage -Recurse
    Copy-Item -LiteralPath (Join-Path $repo 'LICENSE') -Destination $stage
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '使用说明.md') -Destination $stage

    $backup = $null
    if (Test-Path -LiteralPath $publish) {
        $backup = Join-Path $publishRoot ('win-x64-previous-' + [Guid]::NewGuid().ToString('N'))
        [IO.Directory]::Move($publish, $backup)
    }
    try { [IO.Directory]::Move($stage, $publish) }
    catch {
        if ($backup) { [IO.Directory]::Move($backup, $publish) }
        throw
    }
    if ($backup) { Write-Host "Previous package saved at $backup" }

    $pendingArchive = $archive + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.Compression.ZipFile]::CreateFromDirectory($publish, $pendingArchive,
            [IO.Compression.CompressionLevel]::Optimal, $false)
        [IO.File]::Move($pendingArchive, $archive, $true)
    }
    finally {
        if (Test-Path -LiteralPath $pendingArchive) { Remove-Item -LiteralPath $pendingArchive }
    }
    Get-Item -LiteralPath $archive
}
catch {
    Write-Error $_
}
