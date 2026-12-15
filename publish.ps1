#Requires -Version 5
<#
  publish.ps1 - baut den AutoClicker als EINE einzelne EXE in den Ordner publish/.
  Nutzt dotnet publish (Release, win-x64, self-contained, SingleFile).
  Die publish-Eigenschaften (Kompression, eingebettetes Debug usw.) stehen
  bereits im csproj und greifen uber -c Release.
  Fehler  -> Meldung nach stderr + Exit-Code 1. Erfolg -> Exit-Code 0.
#>

$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot

$project = 'src\AutoClicker\AutoClicker.csproj'
$outDir  = 'publish'

Write-Host 'Veroeffentliche AutoClicker (Release, win-x64, self-contained, SingleFile) ...'
dotnet publish $project -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $outDir
if ($LASTEXITCODE -ne 0) {
    [Console]::Error.WriteLine("FEHLER: dotnet publish fehlgeschlagen (Exit-Code $LASTEXITCODE).")
    exit 1
}

$outPath = Join-Path $PSScriptRoot $outDir
if (-not (Test-Path -LiteralPath $outPath)) {
    [Console]::Error.WriteLine("FEHLER: Ausgabeordner fehlt: $outPath")
    exit 1
}

# Genau eine AutoClicker.exe muss vorhanden sein.
$exe = @(Get-ChildItem -LiteralPath $outPath -File | Where-Object { $_.Name -ieq 'AutoClicker.exe' })
if ($exe.Count -ne 1) {
    [Console]::Error.WriteLine("FEHLER: Erwarte genau eine AutoClicker.exe in $outPath, gefunden: $($exe.Count).")
    exit 1
}
$exePath = $exe[0].FullName

# Aufraeumen: Debug-/Doku-Reste loeschen, exotische Reste nur melden.
$all         = @(Get-ChildItem -LiteralPath $outPath -Force)
$files       = @($all | Where-Object { -not $_.PSIsContainer })
$dirs        = @($all | Where-Object { $_.PSIsContainer })
$junkPattern = '\.(pdb|xml)$'

foreach ($f in @($files | Where-Object { $_.Name -match $junkPattern })) {
    Write-Host ("Entferne {0}" -f $f.Name)
    Remove-Item -LiteralPath $f.FullName -Force
}

$leftovers = @($files | Where-Object { ($_.Name -ine 'AutoClicker.exe') -and ($_.Name -notmatch $junkPattern) })
foreach ($f in $leftovers) {
    Write-Warning ("Uebrig gebliebene Datei im publish-Ordner (nicht geloescht): {0}" -f $f.Name)
}
foreach ($d in $dirs) {
    Write-Warning ("Uebrig gebliebenes Unterverzeichnis im publish-Ordner: {0}" -f $d.Name)
}

$sizeMb = [math]::Round($exe[0].Length / 1MB, 1).ToString('0.0', [System.Globalization.CultureInfo]::InvariantCulture)
Write-Host '----------------------------------------'
Write-Host ('Fertig: {0}' -f $exePath)
Write-Host ('Groesse: {0} MB' -f $sizeMb)
exit 0
