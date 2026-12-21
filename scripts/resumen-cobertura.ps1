# Resume los coverage.cobertura.xml generados por coverlet (dotnet test
# --collect:"XPlat Code Coverage") en una tabla por ensamblado de producción.
#
# Uso:
#   powershell -NoProfile -ExecutionPolicy Bypass -File scripts\resumen-cobertura.ps1
#   ... -SearchPath <carpeta> -Output <fichero.md>
#
# No ejecuta pruebas ni modifica nada: solo lee y agrega resultados. La cobertura
# es por línea cubierta (una línea cuenta si cualquiera de sus apariciones en las
# clases tiene hits > 0) y por rama declarada en cobertura.

param(
    [string]$SearchPath = '',
    [string]$Output = ''
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
if ([string]::IsNullOrWhiteSpace($SearchPath)) { $SearchPath = Join-Path $root 'TestResults' }
if (-not (Test-Path -LiteralPath $SearchPath)) { throw "No existe la carpeta de resultados: $SearchPath" }

function Write-Utf8 {
    param([string]$Path, [string]$Text)
    $utf8 = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($Path, $Text, $utf8)
}

$files = @(Get-ChildItem -LiteralPath $SearchPath -Recurse -File -Filter 'coverage.cobertura.xml')
if ($files.Count -eq 0) { throw "No se encontró ningún coverage.cobertura.xml bajo $SearchPath" }

# Líneas por clave (módulo + fichero + número): el máximo de hits entre clases.
$lines = @{}
# Ramas por condición declarada en cobertura (coverage es un porcentaje).
$branchCovered = @{}
$branchTotal = @{}

foreach ($file in $files) {
    [xml]$doc = Get-Content -LiteralPath $file.FullName -Encoding UTF8
    foreach ($package in @($doc.coverage.packages.package)) {
        $module = [string]$package.name
        if (-not $lines.ContainsKey($module)) { $lines[$module] = @{} }
        if (-not $branchCovered.ContainsKey($module)) { $branchCovered[$module] = 0.0; $branchTotal[$module] = 0.0 }

        foreach ($class in @($package.classes.class)) {
            $fileName = [string]$class.filename
            foreach ($line in @($class.lines.line)) {
                if ($null -eq $line) { continue }
                $key = '{0}|{1}|{2}' -f $module, $fileName, $line.number
                $hits = [int]$line.hits
                if (-not $lines[$module].ContainsKey($key) -or $hits -gt $lines[$module][$key]) {
                    $lines[$module][$key] = $hits
                }
                foreach ($condition in @($line.conditions.condition)) {
                    if ($null -eq $condition) { continue }
                    $branchTotal[$module] += 1.0
                    $coverage = ([string]$condition.coverage).TrimEnd('%')
                    $branchCovered[$module] += ([double]::Parse($coverage, [System.Globalization.CultureInfo]::InvariantCulture)) / 100.0
                }
            }
        }
    }
}

$rows = foreach ($module in ($lines.Keys | Sort-Object)) {
    $all = $lines[$module]
    $total = $all.Count
    $covered = @($all.Values | Where-Object { $_ -gt 0 }).Count
    $percent = if ($total -eq 0) { 0 } else { [Math]::Round(100.0 * $covered / $total, 1) }
    $branchPercent = if ($branchTotal[$module] -eq 0) { $null } else { [Math]::Round(100.0 * $branchCovered[$module] / $branchTotal[$module], 1) }
    [pscustomobject]@{
        Modulo = $module; Cubiertas = $covered; Total = $total; Porcentaje = $percent; Ramas = $branchPercent
    }
}

$totalLines = ($rows | Measure-Object -Property Total -Sum).Sum
$coveredLines = ($rows | Measure-Object -Property Cubiertas -Sum).Sum
$totalPercent = if ($totalLines -eq 0) { 0 } else { [Math]::Round(100.0 * $coveredLines / $totalLines, 1) }

$md = New-Object System.Collections.ArrayList
[void]$md.Add('# Cobertura de pruebas')
[void]$md.Add('')
[void]$md.Add('Resultados de: ' + $SearchPath)
[void]$md.Add('')
[void]$md.Add('| Módulo | Líneas cubiertas | Total | % | Ramas % |')
[void]$md.Add('|---|---:|---:|---:|---:|')
foreach ($row in $rows) {
    $branch = if ($null -eq $row.Ramas) { '' } else { [string]$row.Ramas }
    [void]$md.Add(('| {0} | {1} | {2} | {3} | {4} |' -f $row.Modulo, $row.Cubiertas, $row.Total, $row.Porcentaje, $branch))
}
[void]$md.Add(('| **Total** | **{0}** | **{1}** | **{2}** | |' -f $coveredLines, $totalLines, $totalPercent))
[void]$md.Add('')

$text = ($md -join [Environment]::NewLine) + [Environment]::NewLine
Write-Host $text
if (-not [string]::IsNullOrWhiteSpace($Output)) { Write-Utf8 $Output $text }
