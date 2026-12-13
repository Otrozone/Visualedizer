[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $FfmpegBuildDirectory,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../bin/portable')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Invoke-Checked {
    param([string] $Executable, [string[]] $ToolArguments)
    & $Executable @ToolArguments
    if ($LASTEXITCODE -ne 0) {
        throw "${Executable} exited with code $LASTEXITCODE."
    }
}

$ffmpegBuild = (Resolve-Path -LiteralPath $FfmpegBuildDirectory).ProviderPath
$sourceArchives = @(Get-ChildItem -LiteralPath $ffmpegBuild -File -Filter 'ffmpeg-*.tar.xz')
if ($sourceArchives.Count -ne 1) {
    throw 'The FFmpeg build directory must include exactly one matching source archive.'
}
$tools = @('ffmpeg.exe', 'ffprobe.exe')
$ffmpegNotices = @('COPYING.LGPLv2.1', 'build-ffmpeg-win-x64.sh', $sourceArchives[0].Name)
foreach ($file in $tools + $ffmpegNotices) {
    if (!(Test-Path -LiteralPath (Join-Path $ffmpegBuild $file) -PathType Leaf)) {
        throw "The FFmpeg build directory is missing $file."
    }
}

$output = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$work = (New-Item -ItemType Directory -Path (Join-Path $output ('.stage-' + [guid]::NewGuid()))).FullName
$app = Join-Path $work 'Studio'
$archiveName = 'Visualedizer-Studio-win-x64.zip'
$studio = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).ProviderPath

try {
    Invoke-Checked 'dotnet' @('publish', (Join-Path $studio 'Visualedizer.WinForms.csproj'),
        '--configuration', 'Release', '--runtime', 'win-x64', '--self-contained', 'true', '--output', $app)
    foreach ($file in @('Visualedizer.WinForms.exe', 'hostfxr.dll', 'Media/player.html')) {
        if (!(Test-Path -LiteralPath (Join-Path $app $file) -PathType Leaf)) {
            throw "Studio publish output is missing $file."
        }
    }

    $noticePath = Join-Path $app 'ThirdParty/FFmpeg'
    New-Item -ItemType Directory -Path $noticePath | Out-Null
    foreach ($file in $tools) {
        Copy-Item -LiteralPath (Join-Path $ffmpegBuild $file) -Destination $app
    }
    foreach ($file in $ffmpegNotices) {
        Copy-Item -LiteralPath (Join-Path $ffmpegBuild $file) -Destination $noticePath
    }
    Copy-Item -LiteralPath (Join-Path $studio '../LICENSE') -Destination (Join-Path $app 'LICENSE.txt')

    $ffmpeg = Join-Path $app 'ffmpeg.exe'
    $ffprobe = Join-Path $app 'ffprobe.exe'
    $fixture = Join-Path $work 'Two tracks.mkv'
    Invoke-Checked $ffmpeg @('-v', 'error', '-nostdin', '-f', 'lavfi', '-i', 'sine=frequency=440:duration=1',
        '-f', 'lavfi', '-i', 'sine=frequency=880:duration=1', '-map', '0:a', '-map', '1:a',
        '-c:a', 'pcm_s16le', $fixture)
    $probe = Invoke-Checked $ffprobe @('-v', 'error', '-protocol_whitelist', 'file,pipe',
        '-select_streams', 'a', '-show_entries', 'stream=index', '-of', 'json', '-i', $fixture) | ConvertFrom-Json
    if ($probe.streams.Count -ne 2) {
        throw 'Bundled ffprobe did not find both audio tracks in the test file.'
    }
    $pcm = Join-Path $work 'Decoded audio.pcm'
    Invoke-Checked $ffmpeg @('-v', 'error', '-nostdin', '-xerror', '-protocol_whitelist', 'file,pipe',
        '-copyts', '-start_at_zero', '-i', $fixture, '-map', "0:$($probe.streams[1].index)",
        '-af', 'aresample=22050:async=1:first_pts=0', '-ac', '1', '-c:a', 'pcm_f32le', '-f', 'f32le', $pcm)
    $pcmBytes = (Get-Item -LiteralPath $pcm).Length
    $decodedSeconds = $pcmBytes / (4 * 22050)
    if ($pcmBytes % 4 -ne 0 -or [Math]::Abs($decodedSeconds - 1) -gt 0.02) {
        throw 'Bundled FFmpeg did not decode one second of mono audio from the second track.'
    }

    $zip = Join-Path $work $archiveName
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $zip)
    $destination = Join-Path $output $archiveName
    Move-Item -LiteralPath $zip -Destination $destination -Force
    Write-Output $destination
}
finally {
    $resolvedWork = (Resolve-Path -LiteralPath $work).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolvedWork) -eq (Resolve-Path -LiteralPath $output).ProviderPath) {
        Remove-Item -LiteralPath $resolvedWork -Recurse -Force
    }
}
