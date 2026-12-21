# Comprueba la integridad del repositorio Git y de sus worktrees.
#
# No modifica nada: solo detecta metadatos danados (ficheros a cero, indices
# ilegibles, worktrees rotos) y valida los objetos con git fsck. Devuelve 0 si
# todo esta correcto y 1 si encuentra problemas.
#
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\verificar-git.ps1
#   ... -SkipFsck    (comprobacion rapida, sin revisar todos los objetos)
#
# Tras un corte de energia conviene ejecutarlo antes de seguir trabajando.

param(
    [switch]$SkipFsck
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$gitDir = Join-Path $root '.git'
$problems = New-Object System.Collections.Generic.List[string]
$notes = New-Object System.Collections.Generic.List[string]

function Add-Problema {
    param([string]$Message)
    $problems.Add($Message) | Out-Null
}

function Invoke-Git {
    param(
        [string[]]$GitArgs,
        [string]$WorkDir = $root
    )
    $output = & git -C $WorkDir @GitArgs 2>&1
    return [pscustomobject]@{
        Code = $LASTEXITCODE
        Text = (($output | Out-String).Trim())
    }
}

function Test-AllZero {
    param([string]$Path)
    $bytes = [System.IO.File]::ReadAllBytes($Path)
    if ($bytes.Length -eq 0) { return $false }
    foreach ($b in $bytes) {
        if ($b -ne 0) { return $false }
    }
    return $true
}

function Test-IndexHeader {
    param([string]$Path)
    if (-not (Test-Path -LiteralPath $Path)) {
        Add-Problema "Falta el indice: $Path"
        return
    }
    $stream = [System.IO.File]::OpenRead($Path)
    try {
        $header = New-Object byte[] 4
        $read = $stream.Read($header, 0, 4)
        if ($read -ne 4 -or [System.Text.Encoding]::ASCII.GetString($header) -ne 'DIRC') {
            Add-Problema "Indice con cabecera invalida: $Path"
        }
    }
    finally {
        $stream.Dispose()
    }
}

if (-not (Test-Path -LiteralPath $gitDir)) {
    Write-Output "ERROR: no se encontro .git en $root"
    exit 1
}

# 1) Indice y HEAD principales
Test-IndexHeader (Join-Path $gitDir 'index')
$headPath = Join-Path $gitDir 'HEAD'
if (-not (Test-Path -LiteralPath $headPath) -or (Get-Item -LiteralPath $headPath).Length -eq 0) {
    Add-Problema "HEAD principal ausente o vacio: $headPath"
}

# 2) Cualquier fichero de metadatos completamente a cero (salvo objects, que
#    se valida con git fsck). Incluye worktrees, refs, info y config.
$objectsPattern = (Join-Path $gitDir 'objects') + '\*'
$zeroFiles = @(Get-ChildItem -LiteralPath $gitDir -Recurse -File -Force | Where-Object {
    $_.FullName -notlike $objectsPattern
})
foreach ($file in $zeroFiles) {
    if (Test-AllZero $file.FullName) {
        Add-Problema "Fichero de metadatos a cero: $($file.FullName)"
    }
}

# 3) Worktrees registrados: ruta existente, indice legible y estado ejecutable
$worktrees = Invoke-Git @('worktree', 'list', '--porcelain')
if ($worktrees.Code -ne 0) {
    Add-Problema "git worktree list fallo: $($worktrees.Text)"
}
else {
    $paths = @()
    foreach ($line in ($worktrees.Text -split "`r?`n")) {
        if ($line.StartsWith('worktree ')) {
            $paths += $line.Substring(9)
        }
    }
    if ($paths.Count -eq 0) {
        Add-Problema "git worktree list no devolvio ninguna ruta"
    }
    foreach ($path in $paths) {
        if (-not (Test-Path -LiteralPath $path)) {
            Add-Problema "Worktree registrado pero inexistente: $path"
            continue
        }
        $status = Invoke-Git @('status', '--porcelain=v1', '--untracked-files=no') $path
        if ($status.Code -ne 0) {
            Add-Problema "git status fallo en $path : $($status.Text)"
        }
        else {
            $dirty = @($status.Text -split "`r?`n" | Where-Object { $_.Trim().Length -gt 0 }).Count
            $notes.Add("worktree $path : $dirty fichero(s) modificado(s) sin confirmar") | Out-Null
        }
    }
}

# 4) Metadatos administrativos de cada worktree: indices DIRC y refs validas
$adminRoot = Join-Path $gitDir 'worktrees'
if (Test-Path -LiteralPath $adminRoot) {
    foreach ($admin in (Get-ChildItem -LiteralPath $adminRoot -Directory -Force)) {
        $index = Join-Path $admin.FullName 'index'
        if (Test-Path -LiteralPath $index) {
            Test-IndexHeader $index
        }
        $orig = Join-Path $admin.FullName 'ORIG_HEAD'
        if (Test-Path -LiteralPath $orig) {
            $value = (Get-Content -LiteralPath $orig -Raw).Trim()
            if ($value -notmatch '^[0-9a-fA-F]{40}$') {
                Add-Problema "ORIG_HEAD invalido en $($admin.Name): '$value'"
            }
        }
    }
}

# 5) Objetos y referencias
if (-not $SkipFsck) {
    $fsck = Invoke-Git @('fsck', '--full', '--no-progress', '--no-dangling')
    if ($fsck.Code -ne 0) {
        Add-Problema "git fsck fallo (codigo $($fsck.Code)): $($fsck.Text)"
    }
}

Write-Output "Repositorio: $root"
Write-Output "Worktrees revisados: $(@($notes | Where-Object { $_ -like 'worktree *' }).Count)"
foreach ($note in $notes) {
    Write-Output "  INFO: $note"
}

if ($problems.Count -gt 0) {
    Write-Output ""
    Write-Output "INTEGRIDAD GIT: PROBLEMAS ENCONTRADOS ($($problems.Count))"
    foreach ($problem in $problems) {
        Write-Output "  - $problem"
    }
    Write-Output ""
    Write-Output "No se ha modificado nada. Revisa el informe docs/informes/incidente-integridad-git-2026-12-18.md"
    exit 1
}

Write-Output ""
Write-Output "INTEGRIDAD GIT: OK"
exit 0
