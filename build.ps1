param([switch]$TestBuild)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$sdk = 'obj/sdk/Made23.Blip.dll'
$revision = '24fd48d2a56efabbb49ba46f65a662b48a6bb9e8'
$hash = '4f512bd1ecde1022c126673686e01e2c572af964f1fc2a695d880d388f57b5f2'
if (!(Test-Path $sdk)) {
    New-Item -ItemType Directory -Force obj/sdk | Out-Null
    Invoke-WebRequest "https://huggingface.co/made23/Blip/resolve/$revision/Made23.Blip.dll" -OutFile $sdk
}
if ((Get-FileHash $sdk).Hash -ne $hash) { throw 'SDK checksum mismatch' }
if ($TestBuild) {
    dotnet build -c Release -p:CheckUI=true -o bin/test
} else {
    dotnet publish -c Release -r win-x64 --self-contained true -p:CheckUI=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o bin/release-x64
    if (!$LASTEXITCODE) {
        Copy-Item 'bin/release-x64/Blip Companion.exe' bin/BlipSetup.exe -Force
        Get-FileHash bin/BlipSetup.exe
    }
}
if ($LASTEXITCODE) { throw 'Build failed' }
