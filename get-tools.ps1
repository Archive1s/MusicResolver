# Fills the tools folder with the programs that get embedded in the app. Existing files are kept.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$tools = Join-Path $PSScriptRoot 'tools'
New-Item -ItemType Directory -Force $tools | Out-Null

$ytdlp = Join-Path $tools 'yt-dlp.exe'
if (-not (Test-Path $ytdlp)) {
    # Always the official standalone build: a pip-installed yt-dlp.exe only works where Python is installed.
    $release = 'https://github.com/yt-dlp/yt-dlp/releases/latest/download'
    $partial = "$ytdlp.partial"
    Invoke-WebRequest "$release/yt-dlp.exe" -OutFile $partial -UseBasicParsing
    $sums = [Text.Encoding]::UTF8.GetString((Invoke-WebRequest "$release/SHA2-256SUMS" -UseBasicParsing).Content)
    $expected = ($sums -split "`n" | Where-Object { $_ -match '\syt-dlp\.exe\s*$' }) -replace '\s.*', ''
    if (-not $expected -or (Get-FileHash $partial -Algorithm SHA256).Hash -ne $expected) { Remove-Item $partial; throw 'yt-dlp.exe failed its checksum.' }
    Move-Item $partial $ytdlp
}

foreach ($tool in @{ Name = 'ffmpeg'; Id = 'Gyan.FFmpeg' }, @{ Name = 'deno'; Id = 'DenoLand.Deno' }) {
    $target = Join-Path $tools "$($tool.Name).exe"
    if (Test-Path $target) { continue }
    $found = Get-Command "$($tool.Name).exe" -ErrorAction SilentlyContinue
    if (-not $found) { throw "$($tool.Name) isn't installed. Run: winget install $($tool.Id)   then open a new window and build again." }
    Copy-Item $found.Source $target
}
Write-Host 'Tools are ready.'
