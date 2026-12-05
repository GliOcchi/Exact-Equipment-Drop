param(
    [string]$GameDir = 'E:\Programas\Steam\steamapps\common\Risk of Rain 2',
    [string]$ProfileDir = 'C:\Users\Occhi\AppData\Roaming\com.kesomannen.gale\riskofrain2\profiles\Solo'
)
$ErrorActionPreference = 'Stop'
$env:DOTNET_CLI_HOME = Join-Path $PSScriptRoot 'work\dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
& dotnet build (Join-Path $PSScriptRoot 'src\ExactEquipmentDrop.csproj') -c Release "-p:GameDir=$GameDir" "-p:ProfileDir=$ProfileDir" -p:NuGetAudit=false --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
# Deliberately no deployment step: the installed mod and profile remain intact.
