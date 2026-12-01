# Fails (exit 1) when a release folder or zip contains anything that must not be distributed: hair NIFs or any NIF outside the
# BodySlide collider set (12 collision shapes, used with ousnius's permission), test fixtures, reports, debug output,
# build output (bin/obj) or KS-named hair folders. Usage: check-release.ps1 <folder-or-zip> [-Source]
param([Parameter(Mandatory)][string]$Path, [switch]$Source)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($Path.EndsWith('.zip')) { $z = [IO.Compression.ZipFile]::OpenRead($Path); $entries = $z.Entries | ForEach-Object FullName; $z.Dispose() }
else { $root = (Resolve-Path $Path).Path; $entries = Get-ChildItem $root -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($root.Length + 1) } }
$entries = $entries | ForEach-Object { $_ -replace '/', '\' } | Where-Object { $_ -notmatch '\\$' }
$bad = @()
$allowedNif = '(^|\\)BodySlide\\ShapeData\\SMP Hair Auto\\(CBBE|BHUNP|TBD)\\VirtualHairCollision_[1-4]\.nif$'
foreach ($e in $entries) {
  if ($e -match '\.nif$' -and $e -notmatch $allowedNif) { $bad += "NIF outside the collider set: $e" }
  if ($e -match '(^|\\)(test-fixtures|reports|debug|bsa-cache|output|scratch)(\\|$)') { $bad += "forbidden folder: $e" }
  if ($e -match '(^|\\)(bin|obj)\\') { $bad += "build output: $e" }
  if ($e -match "KS Hairdo's|KSHairdos|\\meshes\\") { $bad += "hair asset path: $e" }
  if ($e -match '\.(esp|esm|esl|bsa|dds|tri|hkx)$') { $bad += "game asset: $e" }
}
$nifs = @($entries | Where-Object { $_ -match $allowedNif }).Count
if ($nifs -gt 12) { $bad += "more than 12 collider NIFs ($nifs)" }
if (-not ($entries | Where-Object { $_ -match '(^|\\)LICENSE(\.txt)?$' })) { $bad += 'LICENSE missing' }
if (-not ($entries | Where-Object { $_ -match '(^|\\)NOTICE(\.txt|\.md)?$' })) { $bad += 'NOTICE missing' }
if ($Source -and ($entries | Where-Object { $_ -match '\.(exe|dll|pdb)$' })) { $bad += 'binaries in the source tree' }
if ($bad.Count) { $bad | ForEach-Object { Write-Host "FAIL  $_" }; exit 1 }
Write-Host "OK  $($entries.Count) files checked, $nifs collider NIFs (BodySlide set), no hair assets, fixtures, reports or build output."
exit 0
