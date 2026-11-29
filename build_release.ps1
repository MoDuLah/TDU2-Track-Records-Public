param(
    [Parameter(Mandatory = $true)][ValidateSet('Public', 'Private')][string]$Edition,
    [string]$RepositoryRoot = $PSScriptRoot,
    [string]$Python = 'python',
    [string]$ArtifactsFolder
)

$ErrorActionPreference = 'Stop'
$projectPath = Join-Path $RepositoryRoot 'TDU2 Track Records\TDU2 Track Records.csproj'
$decoderBuild = Join-Path $RepositoryRoot 'Decoder\build_decoder.ps1'
$verification = Join-Path $RepositoryRoot "verify_$($Edition.ToLowerInvariant())_build.ps1"
$outputRoot = Join-Path $RepositoryRoot 'TDU2 Track Records\bin\Release'
if (-not $ArtifactsFolder) {
    $ArtifactsFolder = Join-Path $RepositoryRoot 'artifacts'
}

$msbuild = Get-Command msbuild.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source
if (-not $msbuild) {
    $vswhere = Join-Path ([Environment]::GetEnvironmentVariable('ProgramFiles(x86)')) 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path -LiteralPath $vswhere) {
        $msbuild = & $vswhere -latest -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' |
            Select-Object -First 1
    }
}
if (-not $msbuild -or -not (Test-Path -LiteralPath $msbuild)) {
    throw 'MSBuild with .NET Framework desktop support was not found.'
}

& $decoderBuild -Python $Python
& $msbuild $projectPath /restore /t:Rebuild /p:Configuration=Release /p:Platform=AnyCPU /m /v:minimal
if ($LASTEXITCODE -ne 0) {
    throw "The $Edition Release application build failed."
}
& $verification -OutputDirectory $outputRoot

$appName = "TDU2 Track Records $Edition"
$version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $outputRoot "$appName.exe")).Version
$releaseVersion = if ($version.Revision -eq 0) { $version.ToString(3) } else { $version.ToString(4) }
$artifactName = "TDU2-Track-Records-$Edition-v$releaseVersion-win"
$stageRoot = Join-Path (Join-Path $ArtifactsFolder ([guid]::NewGuid().ToString('N'))) $appName
$zipPath = Join-Path $ArtifactsFolder "$artifactName.zip"
$releaseFiles = @(
    "$appName.exe",
    "$appName.exe.config",
    'System.Data.SQLite.dll',
    'x64\SQLite.Interop.dll',
    'x86\SQLite.Interop.dll',
    'database.seed.db',
    'Decoder\TDU2TrackRecords.Decoder.exe',
    'Decoder\LICENSE',
    'README.md',
    'THIRD_PARTY_NOTICES.md'
)
foreach ($relativePath in $releaseFiles) {
    $source = Join-Path $outputRoot $relativePath
    $destination = Join-Path $stageRoot $relativePath
    [IO.Directory]::CreateDirectory((Split-Path -Parent $destination)) | Out-Null
    Copy-Item -LiteralPath $source -Destination $destination
}

Compress-Archive -LiteralPath $stageRoot -DestinationPath $zipPath -CompressionLevel Optimal -Force
$hash = Get-FileHash -Algorithm SHA256 -LiteralPath $zipPath
$checksumPath = "$zipPath.sha256"
Set-Content -LiteralPath $checksumPath -Encoding ascii -NoNewline -Value ($hash.Hash + ' *' + (Split-Path -Leaf $zipPath))
$updateOptions = @{
    PackageFolder = $stageRoot
    ArtifactsFolder = $ArtifactsFolder
    ArtifactName = $artifactName
    Files = $releaseFiles
}
$updateAssets = & (Join-Path $RepositoryRoot 'write_update_assets.ps1') @updateOptions

[pscustomobject]@{
    PreviewFolder = $stageRoot
    Zip = $zipPath
    Checksum = $checksumPath
    Sha256 = $hash.Hash
    UpdateAssets = $updateAssets
}
