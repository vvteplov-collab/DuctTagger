$ErrorActionPreference = 'Stop'

$projectRoot = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $projectRoot 'DuctTagger.csproj'
$scriptFile = Join-Path $PSScriptRoot 'DuctTagger.iss'
$isccPath = 'C:\Program Files (x86)\Inno Setup 6\ISCC.exe'

if (-not (Test-Path $isccPath)) {
    throw "ISCC.exe not found at '$isccPath'. Install Inno Setup 6 first."
}

dotnet build $projectFile -c Release | Out-Host
& $isccPath $scriptFile | Out-Host
