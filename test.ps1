# Run on an interactive Windows desktop with FFmpeg on PATH.
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
& ./build.ps1 -TestBuild
$exe = (Resolve-Path 'bin/test/Blip Companion.exe').Path
$folder = New-Item -ItemType Directory -Path ('bin/check-' + [guid]::NewGuid().ToString('N'))
Push-Location $folder.FullName
try {
    Add-Type -AssemblyName System.Drawing
    $canvas = [System.Drawing.Bitmap]::new(1280,720)
    $graphics = [System.Drawing.Graphics]::FromImage($canvas)
    $font = [System.Drawing.Font]::new('Consolas',25)
    try {
        $graphics.Clear([Drawing.Color]::White)
        $lines = 'Test window', 'Password: example-only', 'Email: demo@example.com', 'OTP code: 123456', 'Card: 4242 4242 4242 4242'
        for ($n=0;$n -lt $lines.Count;$n++) {
            $graphics.DrawString($lines[$n],$font,[Drawing.Brushes]::Black,80,(90+$n*90))
        }
        $canvas.Save((Join-Path $folder.FullName 'fixture.png'),[Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $font.Dispose()
        $graphics.Dispose()
        $canvas.Dispose()
    }
    ffmpeg -v error -loop 1 -framerate 24 -i fixture.png -f lavfi -i 'sine=frequency=300:duration=4' -t 4 -pix_fmt yuv420p -c:v libx264 -c:a aac 'Export test 24.mp4'
    if ($LASTEXITCODE) { throw 'Could not generate the fixture' }
    Set-Content flow.flag 1
    $p = Start-Process $exe -WindowStyle Hidden -Wait -PassThru -ArgumentList '--verify-ui'
    if ($p.ExitCode -or (Test-Path error.log)) {
        if (Test-Path error.log) {Get-Content error.log}
        throw 'UI test failed'
    }
    $video = Get-ChildItem 'New export *.mp4' | Select-Object -First 1
    if (!$video -or (Get-ChildItem -Force '.blip-*.mp4')) {throw 'Unexpected export files'}
    function Get-AudioHash($path) {
        $value = ffmpeg -v error -i $path -map 0:a -c copy -f hash -
        if ($LASTEXITCODE) { throw 'Could not read audio' }
        return $value
    }
    if ((Get-AudioHash $video.FullName) -ne (Get-AudioHash 'Export test 24.mp4')) {throw 'Audio changed'}
    $frames = ffprobe -v error -select_streams v:0 -show_entries stream=nb_frames -of csv=p=0 $video.FullName
    if ($frames -ne '96') {throw 'Frame count changed'}
    Write-Output "Passed. Test files are in $folder"
} finally {Pop-Location}
