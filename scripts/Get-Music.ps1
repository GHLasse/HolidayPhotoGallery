<#
.SYNOPSIS
    Downloads the built-in slideshow music (the MP3 files) into src\PhotoGallery.App\Assets\music.

.DESCRIPTION
    The songs are listed in Assets\music\tracks.json, which is part of the repository. The audio itself (about 96 MB)
    is not: it lives in the GitHub Release "music-pack-1" and is checked against the checksum below before it is
    unpacked. Run this once after cloning, then rebuild the app. Without the files the app still works; slideshows
    are just silent.
    To change the pack: upload a new zip as a release "music-pack-2", and change $Pack, $Sha256 and the cache key in
    .github/workflows/build.yml.
#>
[CmdletBinding()]
param(
    [string]$Destination = (Join-Path $PSScriptRoot '..\src\PhotoGallery.App\Assets\music'),
    [string]$Pack = 'music-pack-1',
    [string]$Sha256 = '47cab9e5486788dbde507a24853869b9195f028c702f1890644c16de29bec6ba'
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$url = "https://github.com/GHLasse/HolidayPhotoGallery/releases/download/$Pack/$Pack.zip"
$temp = Join-Path ([IO.Path]::GetTempPath()) ("music-" + [Guid]::NewGuid())
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    $zip = Join-Path $temp "$Pack.zip"
    Write-Host "Downloading $url"
    Invoke-WebRequest -Uri $url -OutFile $zip -UseBasicParsing
    $hash = (Get-FileHash -Path $zip -Algorithm SHA256).Hash
    if ($hash -ne $Sha256) { throw "The music pack does not match its checksum (got $hash)." }
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    Expand-Archive -Path $zip -DestinationPath $Destination -Force
    Write-Host "Music unpacked into $Destination ($((Get-ChildItem $Destination -Filter *.mp3).Count) songs)"
}
finally {
    Remove-Item -Recurse -Force $temp -ErrorAction SilentlyContinue
}
