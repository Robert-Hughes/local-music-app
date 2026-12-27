[CmdletBinding()]
param([string]$Dotnet,[switch]$SkipCore,[switch]$NoRestore)
$ErrorActionPreference='Stop'
$desktop=Split-Path $PSScriptRoot -Parent
$repo=Split-Path $desktop -Parent
if(!$Dotnet){$Dotnet=(Get-Command dotnet.exe -ErrorAction Stop).Source}
$Dotnet=(Resolve-Path $Dotnet).Path
$env:DOTNET_ROOT=Split-Path $Dotnet -Parent
$env:DOTNET_CLI_HOME=Join-Path $desktop 'build\dotnet-home'
$env:NUGET_PACKAGES=Join-Path $desktop '.nuget\packages'
$env:NUGET_HTTP_CACHE_PATH=Join-Path $desktop '.nuget\http'
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE='1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$env:DOTNET_NOLOGO='true'
$target=Join-Path $repo 'core\build\cargo'
$dll=Join-Path $target 'release\local_music_core.dll'
Push-Location $desktop
try {
    if(!$SkipCore){
        $env:CARGO_BUILD_BUILD_DIR=$target
        & cargo build --manifest-path (Join-Path $repo 'core\Cargo.toml') --locked --target-dir $target --release
        if($LASTEXITCODE){throw "Rust build failed: $LASTEXITCODE"}
    }
    if(!(Test-Path $dll)){throw 'Shared core DLL missing. Run without -SkipCore.'}
    $args=@('build','-c','Release','-p:Platform=x64')
    if($NoRestore){$args+='--no-restore'}
    & $Dotnet @args
    if($LASTEXITCODE){throw "Desktop build failed: $LASTEXITCODE"}
    $out=Join-Path $desktop 'bin\x64\Release\net10.0-windows10.0.26100.0\win-x64'
    Copy-Item $dll $out -Force
    Write-Host "Run: $out\LocalMusic.Desktop.exe"
} finally {Pop-Location}
