<#
.SYNOPSIS
    Builds the extension and produces "eXclaude code.vsix".
.DESCRIPTION
    Needs Windows with Visual Studio 2022 (17.14) or later, or its Build Tools, and the .NET SDK.
    The Visual Studio SDK tools come from NuGet, so the extension development workload is not needed.
.PARAMETER Configuration
    Release (default) or Debug.
.PARAMETER OutputDirectory
    Optional folder to copy the finished VSIX to.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File build.ps1
.EXAMPLE
    .\build.ps1 -OutputDirectory D:\Releases
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$OutputDirectory
)

$ErrorActionPreference = 'Stop'

$project = Join-Path $PSScriptRoot 'StudioBridge.csproj'
$vsix = Join-Path $PSScriptRoot "bin\$Configuration\net48\eXclaude code.vsix"

# Claude Code itself is packed into the VSIX. It is not part of this repository.
$claude = Join-Path $PSScriptRoot '..\extension\resources\native-binary\claude.exe'
if (-not (Test-Path -LiteralPath $claude)) {
    throw "claude.exe was not found at '$claude'. Unpack the Claude Code extension for VS Code (Windows x64) so that its 'extension' folder is next to this repository."
}

# Only the original program may be packed: signed by Anthropic and unchanged since.
$signature = Get-AuthenticodeSignature -LiteralPath $claude
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch 'Anthropic') {
    throw "'$claude' does not have a valid signature of Anthropic ($($signature.Status)). Get the original file again."
}

# The VSIX tasks run only in the .NET Framework MSBuild of Visual Studio, not in 'dotnet build'.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) {
    throw 'Visual Studio was not found. Install Visual Studio 2022 (17.14) or later, or its Build Tools.'
}
$msbuild = & $vswhere -latest -prerelease -products * -version '[17.14,)' -requires Microsoft.Component.MSBuild -find 'MSBuild\Current\Bin\MSBuild.exe' |
    Select-Object -First 1
if (-not $msbuild) {
    throw 'MSBuild 17.14 or later was not found. Add it with the Visual Studio Installer.'
}

# Remove the previous package, so that an old one is never taken for the result of this build.
if (Test-Path -LiteralPath $vsix) {
    Remove-Item -LiteralPath $vsix
}

Write-Host "Building $Configuration with $msbuild"
& $msbuild $project -restore '-t:Rebuild' "-p:Configuration=$Configuration" '-p:DeployExtension=false' -m -nologo '-v:minimal'
if ($LASTEXITCODE -ne 0) {
    throw "The build failed (MSBuild exit code $LASTEXITCODE)."
}
if (-not (Test-Path -LiteralPath $vsix)) {
    throw "The build finished, but '$vsix' was not created."
}

if ($OutputDirectory) {
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    $vsix = (Copy-Item -LiteralPath $vsix -Destination $OutputDirectory -Force -PassThru).FullName
}

$manifest = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'source.extension.vsixmanifest') -Raw)
$size = (Get-Item -LiteralPath $vsix).Length / 1MB
Write-Host ''
Write-Host ('Version {0}, {1:N1} MB' -f $manifest.PackageManifest.Metadata.Identity.Version, $size) -ForegroundColor Green
Write-Host $vsix -ForegroundColor Green
