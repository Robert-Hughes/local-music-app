[CmdletBinding()]
param([string]$Executable,[switch]$SkipSmtc,[string]$OpusEncoder)
$ErrorActionPreference='Stop'
$desktop=Split-Path $PSScriptRoot -Parent
$exe=if($Executable){(Resolve-Path $Executable).Path}else{Join-Path $desktop 'bin\x64\Release\net10.0-windows10.0.26100.0\win-x64\LocalMusic.Desktop.exe'}
if(!(Test-Path $exe)){throw 'Run Build.ps1 first'}
$test=Join-Path $desktop ('build\tests\'+[guid]::NewGuid().ToString('N'))
$fixture=Join-Path $test 'fixture'
$profile=Join-Path $test 'profile'
$null=New-Item -ItemType Directory $test -Force
& (Join-Path $PSScriptRoot 'NewFixture.ps1') -Folder $fixture -OpusEncoder $OpusEncoder
$report=Join-Path $test 'smoke.json'
$restore=Join-Path $test 'restore.json'
function Start-MusicTest([string]$mode,[string]$file){
    $arguments=@('--library',('"{0}"' -f $fixture),'--state-dir',('"{0}"' -f $profile),$mode,('"{0}"' -f $file))
    if($SkipSmtc){$arguments+="--skip-smtc"}
    Start-Process $exe -ArgumentList $arguments -PassThru
}
$p=Start-MusicTest '--smoke-log' $report
try{
    if(!$p.WaitForExit(120000)){throw 'Smoke test timed out'}
    if(!(Test-Path $report)){throw 'Smoke report missing'}
    $r=Get-Content $report -Raw | ConvertFrom-Json
    $r.results | Format-Table label,passed,detail -AutoSize
    if(@($r.results | Where-Object {-not $_.passed}).Count){throw 'Smoke checks failed'}
}finally{if(!$p.HasExited){$null=$p.CloseMainWindow()}}
$p=Start-MusicTest '--scan-report' $restore
try{
    $until=(Get-Date).AddSeconds(90)
    while(!(Test-Path $restore) -and (Get-Date) -lt $until -and !$p.HasExited){Start-Sleep -Milliseconds 200}
    if(!(Test-Path $restore)){throw 'Restore report missing'}
    $s=Get-Content $restore -Raw | ConvertFrom-Json
    $s | ConvertTo-Json -Depth 5
    if(!$s.restored){throw 'Playback report missing'}
    $b=$s.restored
    if(!$b.showPlay -or !$b.paused -or !$b.shuffle -or $b.repeat -ne 1 -or $b.queueCount -ne 3 -or $b.index -ne 0 -or [math]::Abs($b.position-2350) -gt 500){throw 'Paused restoration mismatch'}
    if(@($b.order | Sort-Object -Unique).Count -ne 3){throw 'Restored order not a permutation'}
} finally {if(!$p.HasExited){$null=$p.CloseMainWindow();$null=$p.WaitForExit(10000)}}
Write-Host "Desktop smoke and separate-process restore passed: $test"
