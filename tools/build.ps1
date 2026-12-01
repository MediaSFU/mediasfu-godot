# Builds the sample's C# (the add-on, the two SDK assemblies and the sample) with a .NET 8 SDK.
# Godot's editor-run uses .godot/mono/temp/bin/Debug; -Optimize builds that configuration with JIT optimizations on.
#   tools\build.ps1 [-Optimize]          env: DOTNET_ROOT (default: ..\mediasfu-godot-proof\.tools\dotnet)
param([switch]$Optimize)
$root = Split-Path -Parent $PSScriptRoot
if (-not $env:DOTNET_ROOT) { $env:DOTNET_ROOT = Join-Path $root '..\mediasfu-godot-proof\.tools\dotnet' }
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$extra = @()
if ($Optimize) { $extra += '-p:Optimize=true' }
& dotnet build (Join-Path $root 'MediaSfuGodot.csproj') @extra -nologo -v:q
exit $LASTEXITCODE
