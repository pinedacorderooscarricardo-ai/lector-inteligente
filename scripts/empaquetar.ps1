# Crea un ZIP con el codigo fuente usando una lista positiva de contenido.
#
# No modifica el arbol de trabajo: copia solo archivos fuente permitidos a una
# carpeta temporal, construye el ZIP alli, inspecciona su contenido y solo
# entonces lo entrega en el destino. Quedan fuera .git, bin, obj, TestResults,
# tests/artifacts, logs, publicaciones, APK/AAB/MSIX e instaladores compilados.
#
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\empaquetar.ps1
#   ... -OutputPath C:\ruta\LectorInteligente-Fuentes.zip

param(
    [string]$OutputPath = ''
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path $env:USERPROFILE 'Desktop\LectorInteligente-Codigo.zip'
}

$root = Split-Path -Parent $PSScriptRoot
$workRoot = Join-Path ([System.IO.Path]::GetTempPath()) ('lector-paquete-' + [Guid]::NewGuid().ToString('N'))
$stage = Join-Path $workRoot 'LectorInteligente'
$tempZip = Join-Path $workRoot 'LectorInteligente-Fuentes.zip'

$watch = [System.Diagnostics.Stopwatch]::StartNew()

# Archivos de configuracion y documentacion en la raiz del repositorio.
$rootFiles = @(
    '.editorconfig',
    '.gitignore',
    'ARCHITECTURE.md',
    'CHANGELOG.md',
    'CONTRIBUTING.md',
    'DATABASE.md',
    'Directory.Build.props',
    'global.json',
    'LectorInteligente.sln',
    'README.md',
    'RELEASE.md',
    'SECURITY.md',
    'SECURITY_AUDIT.md',
    'TESTING.md'
)

# Raices de codigo y documentacion incluidas de forma explicita.
$sourceRoots = @(
    'src',
    'tests',
    'docs',
    'installer',
    'scripts',
    '.github'
)

$excludedDirSegments = @(
    '.git', '.vs', 'bin', 'obj', 'TestResults', 'artifacts',
    'node_modules', 'publish', 'dist', 'out'
)

$excludedExtensions = @(
    '.trx', '.coverage', '.wav', '.db', '.db-wal', '.db-shm', '.db-journal',
    '.log', '.apk', '.aab', '.msix', '.msi', '.zip', '.nupkg', '.exe', '.dll',
    '.pdb', '.user', '.suo', '.tmp', '.bak', '.key', '.pfx', '.p12', '.pem',
    '.snk', '.cache', '.class', '.dex'
)

$requiredEntries = @(
    'README.md',
    'Directory.Build.props',
    'LectorInteligente.sln',
    'src/Lector.Core/Lector.Core.csproj',
    'tests/Lector.Core.Tests/Lector.Core.Tests.csproj',
    'scripts/empaquetar.ps1'
)

$secretPatterns = @(
    '-----BEGIN [A-Z ]*PRIVATE KEY-----',
    '\bgh[pousr]_[A-Za-z0-9]{30,}\b',
    '\bgithub_pat_[A-Za-z0-9_]{30,}\b',
    '\bAKIA[0-9A-Z]{16}\b',
    '\bsk-[A-Za-z0-9]{20,}\b',
    '\bxox[abprs]-[A-Za-z0-9-]{10,}\b'
)

function Get-RelativeZipPath {
    param(
        [Parameter(Mandatory = $true)][string]$BasePath,
        [Parameter(Mandatory = $true)][string]$FullPath
    )
    $base = [System.IO.Path]::GetFullPath($BasePath).TrimEnd([char[]]@('\', '/'))
    $full = [System.IO.Path]::GetFullPath($FullPath)
    if (-not $full.StartsWith($base + [System.IO.Path]::DirectorySeparatorChar,
            [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "Ruta fuera de la raiz del proyecto: $FullPath"
    }
    return $full.Substring($base.Length + 1).Replace('\', '/')
}

function Test-ExcludedFileName {
    param([string]$Name)
    if ([string]::IsNullOrWhiteSpace($Name)) { return $true }
    $lower = $Name.ToLowerInvariant()
    if ($lower -eq '.env' -or $lower.StartsWith('.env.') -or $lower.StartsWith('id_rsa')) { return $true }
    if ($lower -eq 'coverage.cobertura.xml' -or $lower.StartsWith('coverage.')) { return $true }
    if ($lower -match '\.coverage\.xml$' -or $lower -match '\.cobertura\.xml$') { return $true }
    $ext = [System.IO.Path]::GetExtension($lower)
    return $excludedExtensions -contains $ext
}

function Test-ExcludedRelativePath {
    param([string]$RelativePath)
    $parts = $RelativePath.Split('/')
    for ($i = 0; $i -lt ($parts.Length - 1); $i++) {
        if ($excludedDirSegments -contains $parts[$i].ToLowerInvariant()) { return $true }
    }
    return Test-ExcludedFileName $parts[$parts.Length - 1]
}

function Test-ContainsSecret {
    param([string]$Path)
    $ext = [System.IO.Path]::GetExtension($Path).ToLowerInvariant()
    $textExtensions = @(
        '.cs', '.csproj', '.props', '.targets', '.md', '.ps1', '.yml', '.yaml',
        '.json', '.xml', '.iss', '.txt', '.config', '.sln', '.appxmanifest'
    )
    if (($textExtensions -contains $ext) -or ([System.IO.Path]::GetFileName($Path) -in @('.editorconfig', '.gitignore'))) {
        $content = [System.IO.File]::ReadAllText($Path)
        foreach ($pattern in $secretPatterns) {
            if ([System.Text.RegularExpressions.Regex]::IsMatch($content, $pattern)) {
                return $pattern
            }
        }
    }
    return $null
}

function Fail-Package {
    param([string]$Message)
    throw $Message
}

try {
    New-Item -ItemType Directory -Path $stage -Force | Out-Null

    $copied = 0
    foreach ($name in $rootFiles) {
        $source = Join-Path $root $name
        if (Test-Path -LiteralPath $source -PathType Leaf) {
            Copy-Item -LiteralPath $source -Destination (Join-Path $stage $name)
            $copied++
        }
    }

    foreach ($dirName in $sourceRoots) {
        $sourceDir = Join-Path $root $dirName
        if (-not (Test-Path -LiteralPath $sourceDir -PathType Container)) { continue }
        Get-ChildItem -LiteralPath $sourceDir -Recurse -File -Force | ForEach-Object {
            $relative = Get-RelativeZipPath -BasePath $root -FullPath $_.FullName
            if (Test-ExcludedRelativePath $relative) { return }
            $destination = Join-Path $stage ($relative.Replace('/', '\'))
            $parent = Split-Path -Parent $destination
            if (-not (Test-Path -LiteralPath $parent)) {
                New-Item -ItemType Directory -Path $parent -Force | Out-Null
            }
            Copy-Item -LiteralPath $_.FullName -Destination $destination
            $copied++
        }
    }

    if ($copied -eq 0) { Fail-Package 'No se encontro contenido fuente para empaquetar.' }

    # Revision de contenido en staging: credenciales o claves privadas de alta
    # confianza impiden entregar el paquete. Solo se informa el archivo.
    Get-ChildItem -LiteralPath $stage -Recurse -File -Force | ForEach-Object {
        $pattern = Test-ContainsSecret -Path $_.FullName
        if ($null -ne $pattern) {
            $relative = Get-RelativeZipPath -BasePath $stage -FullPath $_.FullName
            Fail-Package "Posible secreto en el paquete ($relative); no se entrega el ZIP."
        }
    }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory(
        $stage, $tempZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

    # Inspeccion del ZIP real antes de moverlo al destino.
    $archive = [System.IO.Compression.ZipFile]::OpenRead($tempZip)
    $entryNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    try {
        foreach ($entry in $archive.Entries) {
            if ([string]::IsNullOrEmpty($entry.Name)) { continue }
            $name = $entry.FullName.Replace('\', '/')
            if ($name.StartsWith('/') -or $name -match '^[A-Za-z]:' -or
                $name -match '(^|/)\.\.(/|$)' -or $name.Contains(':')) {
                Fail-Package "Entrada de ZIP con ruta no permitida: $name"
            }
            $segments = $name.Split('/')
            for ($i = 0; $i -lt ($segments.Length - 1); $i++) {
                if ($excludedDirSegments -contains $segments[$i].ToLowerInvariant()) {
                    Fail-Package "El ZIP contiene un directorio excluido: $name"
                }
            }
            if (Test-ExcludedFileName $segments[$segments.Length - 1]) {
                Fail-Package "El ZIP contiene un archivo excluido: $name"
            }
            [void]$entryNames.Add($name)
        }
    }
    finally {
        $archive.Dispose()
    }

    foreach ($required in $requiredEntries) {
        if (-not $entryNames.Contains($required)) {
            Fail-Package "Falta un archivo obligatorio en el ZIP: $required"
        }
    }
    if ($entryNames.Count -lt 50) {
        Fail-Package "El ZIP parece incompleto: solo $($entryNames.Count) archivos."
    }

    $destinationDir = Split-Path -Parent $OutputPath
    if (-not [string]::IsNullOrWhiteSpace($destinationDir) -and
        -not (Test-Path -LiteralPath $destinationDir)) {
        New-Item -ItemType Directory -Path $destinationDir -Force | Out-Null
    }
    [System.IO.File]::Copy($tempZip, $OutputPath, $true)
    $hash = (Get-FileHash -LiteralPath $OutputPath -Algorithm SHA256).Hash
    $size = (Get-Item -LiteralPath $OutputPath).Length

    Write-Host ("Paquete de fuentes creado: {0}" -f $OutputPath) -ForegroundColor Green
    Write-Host ("  Archivos incluidos: {0}" -f $entryNames.Count)
    Write-Host ("  Tamano: {0:N0} bytes" -f $size)
    Write-Host ("  SHA-256: {0}" -f $hash)
    Write-Host ("  Validacion: sin .git, bin, obj, TestResults, artifacts ni artefactos de compilacion.") -ForegroundColor Green
    Write-Host ("  Duracion: {0:N1} s" -f $watch.Elapsed.TotalSeconds)
}
catch {
    Write-Host ("ERROR: no se creo el paquete: {0}" -f $_.Exception.Message) -ForegroundColor Red
    exit 1
}
finally {
    if (Test-Path -LiteralPath $workRoot) {
        Remove-Item -LiteralPath $workRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
