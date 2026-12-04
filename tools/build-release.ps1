# Builds a release zip that opens everywhere (Windows XP/7/10/11, 7-Zip, WinRAR, Linux unzip and KDE/GNOME, macOS, Vortex, MO2).
#
#   powershell -ExecutionPolicy Bypass -File build-release.ps1 -Folder <folder> -Zip <out.zip> [-TopName <name>]
#
# Why this script exists: Compress-Archive in Windows PowerShell 5.1 writes folder separators as BACKSLASHES inside the zip
# (the zip standard requires '/'). Windows Explorer and 7-Zip forgive that, but Linux GUI unpackers, macOS and some older tools
# create one flat file called "SMP Hair Auto\Accessibility.dll" instead of folders, or refuse the archive. The .NET ZipArchive
# class also sets the "data descriptor" flag on every file; this script writes the plainest possible zip itself instead.
#
# What this script writes: Deflate (or Stored for empty/incompressible files) entries, names with '/', a directory entry for
# every folder (name ends in '/'), CRC and sizes written in every local header (general-purpose flags = 0, no data descriptors),
# version needed 20, no ZIP64 records (only needed above 4 GB / 65,535 entries; the script refuses such input),
# no extra fields, no attributes. The folder's own name (or -TopName) is the single top-level folder inside the zip.
param(
    [Parameter(Mandatory)][string]$Folder,
    [Parameter(Mandatory)][string]$Zip,
    [string]$TopName,
    [string]$SevenZip   # optional: also write this .7z (LZMA2, non-solid, same top-level folder) with 7-Zip
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Add-Type -Language CSharp -TypeDefinition @'
using System; using System.Collections.Generic; using System.IO; using System.IO.Compression; using System.Text;
public static class PlainZip {
    static uint[] T = MakeTable();
    static uint[] MakeTable() { var t = new uint[256]; for (uint i = 0; i < 256; i++) { uint c = i; for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1; t[i] = c; } return t; }
    static uint Crc(byte[] b, int n) { uint crc = 0xFFFFFFFFu; for (int i = 0; i < n; i++) crc = T[(crc ^ b[i]) & 0xFF] ^ (crc >> 8); return ~crc; }
    static void U16(Stream s, int v) { s.WriteByte((byte)v); s.WriteByte((byte)(v >> 8)); }
    static void U32(Stream s, uint v) { U16(s, (int)(v & 0xFFFF)); U16(s, (int)(v >> 16)); }
    static void DosTime(DateTime t, out int time, out int date) { if (t.Year < 1980) t = new DateTime(1980, 1, 1); time = (t.Hour << 11) | (t.Minute << 5) | (t.Second / 2); date = ((t.Year - 1980) << 9) | (t.Month << 5) | t.Day; }
    class Ent { public byte[] Name; public int Method, Time, Date, Flags; public uint Crc, CSize, USize, Off; }
    public static int Write(string zipPath, string[] names, string[] files) {
        var ents = new List<Ent>();
        using (var o = new FileStream(zipPath, FileMode.CreateNew, FileAccess.Write)) {
            for (int idx = 0; idx < names.Length; idx++) {
                string file = files[idx]; bool dir = string.IsNullOrEmpty(file);
                var e = new Ent(); e.Name = new UTF8Encoding(false).GetBytes(names[idx]);
                bool ascii = true; foreach (byte b in e.Name) if (b > 127) ascii = false;
                e.Flags = ascii ? 0 : 0x800;
                if (o.Position > 0xF0000000L || ents.Count >= 65000) throw new Exception("archive too large for a plain (non-ZIP64) zip");
                e.Off = (uint)o.Position;
                byte[] data = new byte[0], comp = data; uint crc = 0; DateTime wt = new DateTime(1980, 1, 1);
                if (!dir) {
                    wt = File.GetLastWriteTime(file);
                    var ms = new MemoryStream(); using (var fi = File.OpenRead(file)) { fi.CopyTo(ms); } data = ms.ToArray(); comp = data;
                    if (data.LongLength > 0xF0000000L) throw new Exception("file too large: " + file);
                    crc = Crc(data, data.Length);
                }
                e.Method = 0;
                if (!dir && data.Length > 0) {
                    var cm = new MemoryStream(); using (var ds = new DeflateStream(cm, CompressionLevel.Optimal, true)) { ds.Write(data, 0, data.Length); }
                    if (cm.Length < data.Length) { comp = cm.ToArray(); e.Method = 8; }
                }
                e.Crc = crc; e.CSize = (uint)comp.Length; e.USize = (uint)data.Length; DosTime(wt, out e.Time, out e.Date);
                U32(o, 0x04034b50); U16(o, 20); U16(o, e.Flags); U16(o, e.Method); U16(o, e.Time); U16(o, e.Date);
                U32(o, e.Crc); U32(o, e.CSize); U32(o, e.USize); U16(o, e.Name.Length); U16(o, 0); o.Write(e.Name, 0, e.Name.Length);
                o.Write(comp, 0, comp.Length); ents.Add(e);
            }
            long cdStart = o.Position;
            foreach (var e in ents) {
                U32(o, 0x02014b50); U16(o, 20); U16(o, 20); U16(o, e.Flags); U16(o, e.Method); U16(o, e.Time); U16(o, e.Date);
                U32(o, e.Crc); U32(o, e.CSize); U32(o, e.USize); U16(o, e.Name.Length); U16(o, 0); U16(o, 0); U16(o, 0); U16(o, 0); U32(o, 0); U32(o, e.Off);
                o.Write(e.Name, 0, e.Name.Length);
            }
            long cdSize = o.Position - cdStart;
            U32(o, 0x06054b50); U16(o, 0); U16(o, 0); U16(o, ents.Count); U16(o, ents.Count); U32(o, (uint)cdSize); U32(o, (uint)cdStart); U16(o, 0);
        }
        return ents.Count;
    }
}
'@
$root = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\', '/')
if (-not $TopName) { $TopName = Split-Path -Leaf $root }
$zipFull = [IO.Path]::GetFullPath($Zip)
if ($zipFull.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw "the zip must not be written inside the folder being zipped" }
if (Test-Path -LiteralPath $zipFull) { Remove-Item -LiteralPath $zipFull -Force }

# parents before children, ordinal order: the same order on every machine
$items = @(Get-ChildItem -LiteralPath $root -Recurse -Force | Sort-Object { $_.FullName.Substring($root.Length + 1).Replace('\', '/') } -CaseSensitive)
$names = New-Object 'System.Collections.Generic.List[string]'
$files = New-Object 'System.Collections.Generic.List[string]'
$names.Add($TopName + '/'); $files.Add('')
foreach ($i in $items) {
    $rel = $i.FullName.Substring($root.Length + 1).Replace('\', '/')
    if ($i -is [IO.DirectoryInfo]) { $names.Add($TopName + '/' + $rel + '/'); $files.Add('') }
    else { $names.Add($TopName + '/' + $rel); $files.Add($i.FullName) }
}
$count = [PlainZip]::Write($zipFull, $names.ToArray(), $files.ToArray())

# self-check: re-read with .NET, compare every entry's size with the file on disk, fail on anything non-standard
$z = [IO.Compression.ZipFile]::OpenRead($zipFull)
try {
    $bad = @($z.Entries | Where-Object { $_.FullName.Contains('\') -or $_.FullName.StartsWith('/') -or $_.FullName.Contains('..') })
    if ($bad.Count) { throw "zip contains $($bad.Count) entries with backslashes or unsafe names, e.g. $($bad[0].FullName)" }
    foreach ($e in $z.Entries) {
        if ($e.FullName.EndsWith('/')) { continue }
        $src = Join-Path $root ($e.FullName.Substring($TopName.Length + 1).Replace('/', '\'))
        if ((Get-Item -LiteralPath $src).Length -ne $e.Length) { throw "size mismatch: $($e.FullName)" }
    }
    "OK  $($z.Entries.Count) entries ('/' separators, no data descriptors), $([math]::Round((Get-Item $zipFull).Length / 1MB, 1)) MB: $zipFull"
} finally { $z.Dispose() }

if ($SevenZip) {
    $sz = (Get-Command 7z.exe -ErrorAction SilentlyContinue).Source
    if (-not $sz) { $sz = @("$env:ProgramFiles\7-Zip\7z.exe", "${env:ProgramFiles(x86)}\7-Zip\7z.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1 }
    if (-not $sz) { throw '7z.exe not found (install 7-Zip) - needed for -SevenZip' }
    $outFull = [IO.Path]::GetFullPath($SevenZip)
    if (Test-Path -LiteralPath $outFull) { Remove-Item -LiteralPath $outFull -Force }
    $parent = Split-Path -Parent $root
    if ($TopName -ne (Split-Path -Leaf $root)) { throw '-SevenZip needs the folder name to be the top-level name (do not combine with -TopName)' }
    Push-Location $parent
    try { & $sz a -t7z -m0=lzma2 -mx=5 -ms=off -mmt=on $outFull $TopName | Out-Null; if ($LASTEXITCODE -ne 0) { throw "7z failed ($LASTEXITCODE)" } } finally { Pop-Location }
    & $sz t $outFull | Select-String 'Everything is Ok' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw '7z test failed' }
    "OK  .7z written and tested, $([math]::Round((Get-Item $outFull).Length / 1MB, 1)) MB: $outFull"
}
