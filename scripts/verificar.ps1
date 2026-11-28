$ErrorActionPreference = 'Stop'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { $dotnet = 'dotnet' }

$root = Split-Path -Parent $PSScriptRoot

Write-Host '== Version de .NET =='
& $dotnet --version

Write-Host '== Compilacion del nucleo =='
& $dotnet build (Join-Path $root 'src\Lector.Core\Lector.Core.csproj') -v minimal

Write-Host '== Compilacion de infraestructura =='
& $dotnet build (Join-Path $root 'src\Lector.Infrastructure\Lector.Infrastructure.csproj') -v minimal

Write-Host '== Compilacion de la consola (CLI) =='
& $dotnet build (Join-Path $root 'src\Lector.Cli\Lector.Cli.csproj') -v minimal

Write-Host '== Pruebas del nucleo =='
& $dotnet test (Join-Path $root 'tests\Lector.Core.Tests\Lector.Core.Tests.csproj') -v minimal

Write-Host '== Pruebas de infraestructura =='
& $dotnet test (Join-Path $root 'tests\Lector.Infrastructure.Tests\Lector.Infrastructure.Tests.csproj') -v minimal

Write-Host '== Pruebas de la consola (CLI) =='
& $dotnet test (Join-Path $root 'tests\Lector.Cli.Tests\Lector.Cli.Tests.csproj') -v minimal

Write-Host '== Cargas de trabajo instaladas (para compilacion MAUI) =='
& $dotnet workload list

Write-Host '== Verificacion completada =='
