$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'publish\FROG.exe'
if (-not (Test-Path $exe)) {
    Write-Host 'Publication de FROG.exe...'
    dotnet publish (Join-Path $PSScriptRoot 'FrogHub.csproj') -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:IncludeAllContentForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false -o (Join-Path $PSScriptRoot 'publish')
}
Start-Process $exe
