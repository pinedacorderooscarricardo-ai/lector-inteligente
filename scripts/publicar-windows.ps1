# Publica Lector Inteligente para Windows x64 y prepara la cadena de distribucion:
#   1. dotnet publish autocontenido (unpackaged, sin -r global: el TFM de Windows
#      resuelve win-x64 y Android no intenta restaurar un runtime Mono inexistente).
#   2. Instalador Inno Setup opcional (-BuildInstaller) con el script del repo.
#   3. Firma Authenticode opcional (-CertificateThumbprint) de exe e instalador.
#   4. Huella SHA-256 reproducible del instalador o del ejecutable publicado.
#
# Uso:
#   powershell -File scripts/publicar-windows.ps1
#   powershell -File scripts/publicar-windows.ps1 -BuildInstaller
#   powershell -File scripts/publicar-windows.ps1 -BuildInstaller -CertificateThumbprint <huella>
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [string]$PublishDir = '',
    [switch]$SkipPublish,
    [switch]$BuildInstaller,
    [string]$CertificateThumbprint = '',
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = 'net10.0-windows10.0.19041.0'
$project = Join-Path $root 'src\Lector.App\Lector.App.csproj'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }

if (-not $PublishDir) {
    $PublishDir = Join-Path $root "src\Lector.App\bin\$Configuration\$framework\win-x64\publish"
}
$PublishDir = [System.IO.Path]::GetFullPath($PublishDir)

if (-not $SkipPublish) {
    Write-Host '== Publicacion Windows autocontenida ==' -ForegroundColor Cyan
    & $dotnet publish $project -f $framework -c $Configuration `
        --self-contained true -p:WindowsPackageType=None -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish termino con codigo $LASTEXITCODE."
    }
}

$exe = Join-Path $PublishDir 'Lector.App.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    throw "No se encontro el ejecutable publicado: $exe"
}

$installer = $null
if ($BuildInstaller) {
    $iscc = Get-Command ISCC.exe -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty Source
    if (-not $iscc) {
        $candidates = @(
            (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe'),
            (Join-Path $env:ProgramFiles 'Inno Setup 6\ISCC.exe')
        )
        $iscc = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    }
    if (-not $iscc) {
        throw 'No se encontro ISCC.exe (Inno Setup 6). Instalalo o anade su carpeta al PATH.'
    }

    Write-Host '== Instalador Inno Setup ==' -ForegroundColor Cyan
    $iss = Join-Path $root 'installer\LectorInteligente.iss'
    & $iscc "/DPublishDir=$PublishDir" $iss
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC termino con codigo $LASTEXITCODE."
    }
    $installer = Join-Path $root 'LectorInteligente_Setup.exe'
    if (-not (Test-Path -LiteralPath $installer)) {
        throw "No se genero el instalador esperado: $installer"
    }
}

if ($CertificateThumbprint) {
    $signtool = Get-Command signtool.exe -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty Source
    if (-not $signtool) {
        $kitRoots = @(
            (Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'),
            (Join-Path $env:ProgramFiles 'Windows Kits\10\bin')
        ) | Where-Object { Test-Path -LiteralPath $_ }
        foreach ($kitRoot in $kitRoots) {
            $found = Get-ChildItem -LiteralPath $kitRoot -Recurse -Filter signtool.exe -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -match '\\x64\\signtool\.exe$' } |
                Sort-Object FullName -Descending |
                Select-Object -First 1
            if ($found) { $signtool = $found.FullName; break }
        }
    }
    if (-not $signtool) {
        throw 'No se encontro signtool.exe (Windows SDK). Instalalo o anadelo al PATH.'
    }

    Write-Host '== Firma Authenticode ==' -ForegroundColor Cyan
    $targets = @($exe)
    if ($installer) { $targets += $installer }
    foreach ($target in $targets) {
        $signArgs = @('sign', '/sha1', $CertificateThumbprint, '/fd', 'SHA256')
        if ($TimestampUrl) { $signArgs += @('/tr', $TimestampUrl, '/td', 'SHA256') }
        $signArgs += $target
        & $signtool @signArgs
        if ($LASTEXITCODE -ne 0) {
            throw "No se pudo firmar $target (codigo $LASTEXITCODE)."
        }
    }
}

# La huella se calcula despues de firmar: cualquier cambio posterior la invalida.
$artifact = if ($installer) { $installer } else { $exe }
$hash = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
$checksumPath = "$artifact.sha256"
$artifactName = Split-Path -Leaf $artifact
Set-Content -LiteralPath $checksumPath -Value "$hash  $artifactName" -Encoding ASCII

Write-Host "Artefacto: $artifact" -ForegroundColor Green
Write-Host "SHA-256:   $hash"
Write-Host "Huella en: $checksumPath"
