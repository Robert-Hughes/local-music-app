param([Parameter(Mandatory=$true)][string]$Folder,[string]$OpusEncoder)
$ErrorActionPreference = 'Stop'
if(Test-Path -LiteralPath $Folder){throw "Fixture destination already exists: $Folder"}
New-Item -ItemType Directory -Path $Folder | Out-Null
function New-SilentWav([string]$Path) {
    # Original synthetic silence, mono 16-bit PCM at 22.05 kHz, 8 seconds.
    $samples=22050*8
    $stream=[IO.File]::Create($Path)
    $w=New-Object IO.BinaryWriter($stream)
    try {
        $w.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
        $w.Write([int](36+$samples*2))
        $w.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
        $w.Write([int]16);$w.Write([int16]1);$w.Write([int16]1)
        $w.Write([int]22050);$w.Write([int]44100);$w.Write([int16]2);$w.Write([int16]16)
        $w.Write([Text.Encoding]::ASCII.GetBytes('data'));$w.Write([int]($samples*2))
        if($env:LOCAL_MUSIC_HANDOVER_PROBE){
            # Quiet synthetic 523 Hz diagnostic tone (not music).
            $pcm=[int16[]]::new($samples)
            for($i=0;$i -lt $samples;$i++){ $pcm[$i]=[int16](980*[math]::Sin(2*[math]::PI*523*$i/22050)) }
            $bytes=[byte[]]::new($samples*2); [Buffer]::BlockCopy($pcm,0,$bytes,0,$bytes.Length); $w.Write($bytes)
        }else{$w.Write([byte[]]::new($samples*2))}
    } finally { $w.Dispose();$stream.Dispose() }
}
New-SilentWav (Join-Path $Folder 'First.wav')
New-SilentWav (Join-Path $Folder 'Second.wav')
if($OpusEncoder){
    $opus=Join-Path $Folder 'Synthetic.opus'
    & $OpusEncoder -nostdin -v error -i (Join-Path $Folder 'First.wav') -c:a libopus -b:a 64k -metadata 'TITLE=Synthetic Opus' -metadata 'ARTIST=Fixture' -metadata 'RATING=3' -metadata 'ADDED=2026-12-31T12:00:00Z' -metadata 'VIDEOS=[]' $opus
    if($LASTEXITCODE -ne 0){throw 'Synthetic Opus encoder failed'}
    $mp3=Join-Path $Folder 'Synthetic.mp3'
    & $OpusEncoder -nostdin -v error -i (Join-Path $Folder 'First.wav') -c:a libmp3lame -id3v2_version 3 -metadata 'TITLE=Synthetic MP3' -metadata 'ARTIST=Fixture' -metadata 'RATING=4' -metadata 'ADDED=2026-12-31T12:00:00Z' -metadata 'VIDEOS=[]' $mp3
    if($LASTEXITCODE -ne 0){throw 'Synthetic MP3 encoder failed'}
    [IO.File]::WriteAllText((Join-Path $Folder 'Mp3Fixture.m3u'),"#EXTM3U`r`nSynthetic.mp3`r`n",[Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText((Join-Path $Folder 'OpusFixture.m3u'),"#EXTM3U`r`nSynthetic.opus`r`n",[Text.UTF8Encoding]::new($false))
}
[IO.File]::WriteAllText((Join-Path $Folder 'Fixture.m3u'),"#EXTM3U`r`nSecond.wav`r`nFirst.wav`r`nSecond.wav`r`n",[Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllLines((Join-Path $Folder "LongList.m3u8"),@("#EXTM3U")+@(0..980 | ForEach-Object {if($_%2){ "First.wav" } else { "Second.wav" }}),[Text.UTF8Encoding]::new($false))
Add-Type -AssemblyName System.Drawing
$bm=New-Object Drawing.Bitmap 180,180
$g=[Drawing.Graphics]::FromImage($bm)
try {
    $g.Clear([Drawing.Color]::FromArgb(18,58,205))
    $g.FillEllipse([Drawing.Brushes]::Ivory,25,25,130,130)
    $g.FillEllipse([Drawing.Brushes]::RoyalBlue,67,67,46,46)
    $bm.Save((Join-Path $Folder 'Fixture.png'),[Drawing.Imaging.ImageFormat]::Png)
} finally { $g.Dispose();$bm.Dispose() }
# High-frequency original synthetic image stresses downsampling and corner AA.
$checker=[Drawing.Bitmap]::new(192,192)
try {
    for($y=0;$y -lt 192;$y++){
        for($x=0;$x -lt 192;$x++){
            $checker.SetPixel($x,$y,$(if(($x+$y)%2){[Drawing.Color]::White}else{[Drawing.Color]::Black}))
        }
    }
    $checker.Save((Join-Path $Folder 'cover.png'),[Drawing.Imaging.ImageFormat]::Png)
}finally{$checker.Dispose()}
# 96 distinct cover identities across a 981-row playlist for recycler stress.
$stress=Join-Path $Folder 'stress'
New-Item -ItemType Directory $stress | Out-Null
$entries=@()
for($i=0;$i -lt 96;$i++){
    $id=$i.ToString('000')
    $dir=Join-Path $stress $id
    New-Item -ItemType Directory $dir | Out-Null
    $wav=Join-Path $dir ("Track-"+$id+".wav")
    New-Item -ItemType HardLink -Path $wav -Target (Join-Path $Folder 'First.wav') | Out-Null
    $art=[Drawing.Bitmap]::new(90,90)
    $graphics=[Drawing.Graphics]::FromImage($art)
    try{
        $graphics.Clear([Drawing.Color]::FromArgb(20+$i*2,($i*5)%256,($i*7)%256))
        $art.Save((Join-Path $dir 'cover.png'),[Drawing.Imaging.ImageFormat]::Png)
    }finally{$graphics.Dispose();$art.Dispose()}
    $entries+=("stress/"+$id+"/Track-"+$id+".wav")
}
[IO.File]::WriteAllLines((Join-Path $Folder 'ArtStress.m3u8'),@('#EXTM3U')+@(0..980 | ForEach-Object {$entries[$_%$entries.Count]}),[Text.UTF8Encoding]::new($false))