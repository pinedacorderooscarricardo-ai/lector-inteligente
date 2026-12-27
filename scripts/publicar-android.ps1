# Publica Lector Inteligente para Android y prepara la cadena de distribucion:
#   1. Restauracion en modo bloqueado (packages.lock.json versionado).
#   2. dotnet publish firmado con el keystore de release (APK y/o AAB).
#   3. Verificacion independiente de la firma (apksigner para el APK,
#      jarsigner para el AAB).
#   4. Copia del artefacto a la raiz y huella SHA-256 reproducible.
#
# El keystore por defecto lo crea scripts/crear-keystore-android.ps1 en
# keystore/lector-inteligente.keystore (ignorado por Git). La contrasena se
# pide por consola si no se pasa por parametro. Con PKCS12 la clave comparte
# la contrasena del almacen, por lo que AndroidSigningKeyPass es igual a
# AndroidSigningStorePass. Nota MSBuild: una contrasena con ';' se escapa
# como '%3B' en los -p:.
#
# Uso:
#   powershell -File scripts/publicar-android.ps1              # APK + AAB
#   powershell -File scripts/publicar-android.ps1 -Format Apk  # solo APK
#   powershell -File scripts/publicar-android.ps1 -Format Aab  # solo AAB (Play)
[CmdletBinding()]
param(
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateSet('Apk', 'Aab', 'Both')][string]$Format = 'Both',
    [string]$KeystorePath = '',
    [string]$KeyAlias = 'lector-inteligente',
    [string]$StorePassword = '',
    [string]$KeyPassword = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$framework = 'net10.0-android'
$project = Join-Path $root 'src\Lector.App\Lector.App.csproj'

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = 'dotnet' }

# Igual que verificar.ps1: JDK y SDK instalados por perfil de usuario sin
# administrador. Sin JAVA_HOME/ANDROID_HOME validos el TFM Android no compila.
$jdk = $env:JAVA_HOME
if (-not $jdk -or -not (Test-Path -LiteralPath (Join-Path $jdk 'bin\keytool.exe'))) {
    $jdk = Join-Path $env:LOCALAPPDATA 'Microsoft\jdk-17'
}
if (-not (Test-Path -LiteralPath (Join-Path $jdk 'bin\keytool.exe'))) {
    throw "No se encontro keytool.exe bajo '$jdk'. Configura JAVA_HOME o instala el JDK 17 en LOCALAPPDATA."
}
$androidSdk = $env:ANDROID_HOME
if (-not $androidSdk -or -not (Test-Path -LiteralPath $androidSdk)) {
    $androidSdk = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
}
if (-not (Test-Path -LiteralPath $androidSdk)) {
    throw "No se encontro el SDK de Android en '$androidSdk'. Instala el workload: dotnet workload install maui-android."
}
$env:JAVA_HOME = $jdk
$env:ANDROID_HOME = $androidSdk
$env:ANDROID_SDK_ROOT = $androidSdk
$env:PATH = "$(Join-Path $jdk 'bin');$(Join-Path $androidSdk 'platform-tools');$env:PATH"

if (-not $KeystorePath) {
    $KeystorePath = Join-Path $root 'keystore\lector-inteligente.keystore'
}
$KeystorePath = [System.IO.Path]::GetFullPath($KeystorePath)
if (-not (Test-Path -LiteralPath $KeystorePath)) {
    throw "No se encontro el keystore '$KeystorePath'. Crealo una vez con scripts/crear-keystore-android.ps1."
}

if (-not $StorePassword) {
    $secure = Read-Host "Contrasena del keystore (alias '$KeyAlias')" -AsSecureString
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { $StorePassword = [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}
# PKCS12: la contrasena de la clave es la del almacen.
if (-not $KeyPassword) { $KeyPassword = $StorePassword }

# MSBuild parte el valor de -p: en cada ';' de la linea de comandos: el
# separador de formatos se escapa como %3B y MSBuild lo decodifica a ';'.
$formats = switch ($Format) { 'Apk' { 'apk' } 'Aab' { 'aab' } default { 'apk%3Baab' } }

Write-Host '== Restauracion en modo bloqueado ==' -ForegroundColor Cyan
& $dotnet restore $project --locked-mode
if ($LASTEXITCODE -ne 0) {
    throw "dotnet restore termino con codigo $LASTEXITCODE (NU1004: lock desactualizado; ejecuta dotnet restore sin --locked-mode para actualizarlo de forma deliberada)."
}

Write-Host '== Publicacion Android firmada ==' -ForegroundColor Cyan
$publishArgs = @(
    $project, '-f', $framework, '-c', $Configuration,
    '-p:AndroidKeyStore=true',
    "-p:AndroidSigningKeyStore=$KeystorePath",
    "-p:AndroidSigningKeyAlias=$KeyAlias",
    "-p:AndroidSigningStorePass=$StorePassword",
    "-p:AndroidSigningKeyPass=$KeyPassword",
    "-p:AndroidPackageFormats=$formats",
    '-v', 'minimal'
)
& $dotnet publish @publishArgs
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish termino con codigo $LASTEXITCODE."
}

$binDir = Join-Path $root "src\Lector.App\bin\$Configuration\$framework"

function Find-Package {
    param([string]$Pattern)
    Get-ChildItem -LiteralPath $binDir -Recurse -Filter $Pattern -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
}

$apk = $null
$aab = $null
if ($Format -ne 'Aab') {
    $apk = Find-Package '*-Signed.apk'
    if (-not $apk) { throw "No se genero el APK firmado en '$binDir'." }
}
if ($Format -ne 'Apk') {
    $aab = Find-Package '*-Signed.aab'
    if (-not $aab) { throw "No se genero el AAB firmado en '$binDir'." }
}

if ($apk) {
    Write-Host '== Verificacion de la firma del APK (apksigner) ==' -ForegroundColor Cyan
    $apksigner = Get-ChildItem -LiteralPath (Join-Path $androidSdk 'build-tools') -Directory -ErrorAction SilentlyContinue |
        Sort-Object Name -Descending |
        ForEach-Object { Join-Path $_.FullName 'apksigner.bat' } |
        Where-Object { Test-Path -LiteralPath $_ } |
        Select-Object -First 1
    if ($apksigner) {
        & $apksigner verify --print-certs $apk.FullName
        if ($LASTEXITCODE -ne 0) {
            throw "apksigner informo de una firma invalida (codigo $LASTEXITCODE)."
        }
    }
    else {
        Write-Host 'AVISO: no se encontro apksigner.bat en build-tools; firma no verificada de forma independiente.' -ForegroundColor Yellow
    }
}

if ($aab) {
    Write-Host '== Verificacion de la firma del AAB (jarsigner) ==' -ForegroundColor Cyan
    & (Join-Path $jdk 'bin\jarsigner.exe') -verify $aab.FullName
    if ($LASTEXITCODE -ne 0) {
        throw "jarsigner informo de un AAB invalido (codigo $LASTEXITCODE)."
    }
}

$artifacts = @()
if ($apk) {
    $dest = Join-Path $root 'LectorInteligente-android.apk'
    Copy-Item -LiteralPath $apk.FullName -Destination $dest -Force
    $artifacts += $dest
}
if ($aab) {
    $dest = Join-Path $root 'LectorInteligente-android.aab'
    Copy-Item -LiteralPath $aab.FullName -Destination $dest -Force
    $artifacts += $dest
}

# La huella se calcula al final, cuando el artefacto ya no va a cambiar.
foreach ($artifact in $artifacts) {
    $hash = (Get-FileHash -LiteralPath $artifact -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumPath = "$artifact.sha256"
    $artifactName = Split-Path -Leaf $artifact
    Set-Content -LiteralPath $checksumPath -Value "$hash  $artifactName" -Encoding ASCII

    Write-Host "Artefacto: $artifact" -ForegroundColor Green
    Write-Host "SHA-256:   $hash"
    Write-Host "Huella en: $checksumPath"
}
