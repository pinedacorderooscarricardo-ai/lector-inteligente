# Crea el keystore de firma de releases Android de Lector Inteligente.
#
# Android exige la MISMA clave en todas las actualizaciones publicadas: el
# script genera RSA 4096 con validez de 30 anos (PKCS12, estandar moderno) y
# se niega a sobrescribir un keystore existente sin -Force. La contrasena se
# pide por consola (SecureString) y se pasa a keytool con -storepass:env, asi
# que no queda en el historial, en el repo ni en la linea de comandos.
#
# El keystore por defecto (keystore/lector-inteligente.keystore) esta ignorado
# por Git: respalda ese archivo y la contrasena FUERA del repositorio; perder
# cualquiera de los dos impide publicar nuevas versiones de la app.
#
# Uso:
#   powershell -File scripts/crear-keystore-android.ps1
#   powershell -File scripts/crear-keystore-android.ps1 -KeystorePath <ruta> -KeyAlias <alias>
[CmdletBinding()]
param(
    [string]$KeystorePath = '',
    [string]$KeyAlias = 'lector-inteligente',
    # 10950 dias = 30 anos: Android rechaza instalar actualizaciones con una
    # firma cuyo certificado haya expirado, asi que sobra margen de sobra.
    [ValidateRange(1, 36500)][int]$ValidityDays = 10950,
    [string]$DName = 'CN=Lector Inteligente, O=Lector Inteligente',
    [string]$StorePassword = '',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function ConvertFrom-SecureStringPlain {
    param([Parameter(Mandatory = $true)][securestring]$Value)
    $bstr = [System.Runtime.InteropServices.Marshal]::SecureStringToBSTR($Value)
    try { [System.Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [System.Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

# keytool se resuelve como dotnet en los demas scripts: JAVA_HOME, la
# instalacion por perfil del usuario (JDK 17) y por ultimo el PATH.
$keytool = $null
if ($env:JAVA_HOME) {
    $candidate = Join-Path $env:JAVA_HOME 'bin\keytool.exe'
    if (Test-Path -LiteralPath $candidate) { $keytool = $candidate }
}
if (-not $keytool) {
    $candidate = Join-Path $env:LOCALAPPDATA 'Microsoft\jdk-17\bin\keytool.exe'
    if (Test-Path -LiteralPath $candidate) { $keytool = $candidate }
}
if (-not $keytool) {
    $keytool = Get-Command keytool.exe -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty Source
}
if (-not $keytool) {
    throw 'No se encontro keytool.exe. Instala el JDK 17 o anade su carpeta bin al PATH.'
}

if (-not $KeystorePath) {
    $KeystorePath = Join-Path $root 'keystore\lector-inteligente.keystore'
}
$KeystorePath = [System.IO.Path]::GetFullPath($KeystorePath)

if (Test-Path -LiteralPath $KeystorePath) {
    if (-not $Force) {
        throw "Ya existe '$KeystorePath'. Sobrescribir la clave inutiliza las actualizaciones ya publicadas; usa -Force solo tras respaldar el keystore antiguo."
    }
    Write-Host 'AVISO: se sobrescribira el keystore existente (-Force).' -ForegroundColor Yellow
}

if ($StorePassword) {
    Write-Host 'AVISO: contrasena recibida por parametro (solo para automatizacion local).' -ForegroundColor Yellow
}
else {
    $first = Read-Host 'Contrasena del keystore (minimo 12 caracteres)' -AsSecureString
    $second = Read-Host 'Repite la contrasena' -AsSecureString
    $plain = ConvertFrom-SecureStringPlain $first
    $repeated = ConvertFrom-SecureStringPlain $second
    if ($plain -cne $repeated) {
        throw 'Las dos contrasenas no coinciden.'
    }
    if ($plain.Length -lt 12) {
        throw 'La contrasena debe tener al menos 12 caracteres: la clave protege 30 anos de actualizaciones.'
    }
    $StorePassword = $plain
}

# La carpeta puede no existir la primera vez; keystore/ esta ignorado por Git.
$storeDir = Split-Path -Parent $KeystorePath
if ($storeDir -and -not (Test-Path -LiteralPath $storeDir)) {
    New-Item -ItemType Directory -Path $storeDir | Out-Null
}

Write-Host '== Generacion del keystore (RSA 4096, PKCS12) ==' -ForegroundColor Cyan

# La contrasena viaja por el entorno del proceso, no por la linea de comandos.
$env:LECTOR_KEYSTORE_PASS = $StorePassword
try {
    & $keytool -genkeypair -v `
        -keystore $KeystorePath -storetype PKCS12 -alias $KeyAlias `
        -keyalg RSA -keysize 4096 -validity $ValidityDays -dname $DName `
        -storepass:env LECTOR_KEYSTORE_PASS
    if ($LASTEXITCODE -ne 0) {
        throw "keytool termino con codigo $LASTEXITCODE."
    }
}
finally {
    Remove-Item Env:\LECTOR_KEYSTORE_PASS -ErrorAction SilentlyContinue
}

Write-Host ''
Write-Host "Keystore:  $KeystorePath" -ForegroundColor Green
Write-Host "Alias:     $KeyAlias"
Write-Host 'Respalda el archivo y la contrasena FUERA del repositorio (gestor de'
Write-Host 'contrasenas o copia externa): ambos son obligatorios para publicar'
Write-Host 'cualquier actualizacion futura; sin ellos Google Play rechaza la subida.'
Write-Host ''
Write-Host 'Siguiente paso:'
Write-Host '  powershell -File scripts/publicar-android.ps1'
