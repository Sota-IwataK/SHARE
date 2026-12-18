[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][ValidateSet('A','B','Both')][string]$Quest,
    [ValidatePattern('^T[0-6][A-Za-z0-9_-]*$')][string]$Stage='T0',
    [ValidateSet('Solo','Shared')][string]$Mode='Shared',
    [string]$TestId='INPUT2X2-20261120_144300',
    [string]$Room='SHARE-MR-INPUT2X2-20261120',
    [switch]$AutoJoin,[switch]$ArmInputs,[switch]$StartPalm,[switch]$WorldLock,
    [switch]$Install,[string]$Apk,[switch]$Launch,[switch]$Stop,
    [string]$Adb
)
$ErrorActionPreference='Stop'
if (!$Adb) {
    . (Join-Path $PSScriptRoot '../../Tools/Unity6/Resolve-ShareUnity.ps1')
    $Adb=(Resolve-ShareUnity).Adb
}
if($TestId -notmatch '^[A-Za-z0-9_-]{1,48}$'){throw 'Invalid test ID'}
if([string]::IsNullOrWhiteSpace($Room) -or $Room.Length -gt 64){throw 'Invalid room'}
if($Launch -and $Stop){throw 'Use either Launch or Stop'}
if($Install -and (-not $Apk -or -not(Test-Path -LiteralPath $Apk -PathType Leaf))){throw 'Specify the verified common APK'}
if($Install -and [IO.Path]::GetExtension($Apk) -ne '.apk'){throw 'Expected APK file'}
$package='com.DefaultCompany.MRTKv3IRTMRO'
$runFolder=Join-Path $PSScriptRoot ('runs\'+(Get-Date -Format 'yyyyMMdd_HHmmss_fff')+'_'+[Guid]::NewGuid().ToString('N').Substring(0,8))
New-Item -ItemType Directory -Path $runFolder | Out-Null
$devices=@(
    @{quest='A';serial='340YC10G7L02HH';participant='User1';metaUsername='seki.lab';rosIp='192.168.11.47'},
    @{quest='B';serial='340YC10H0807SR';participant='User2';metaUsername='Sir0_y_k';rosIp='192.168.11.30'}
)
function Invoke-Adb([string[]]$AdbArgs) {
    # Windows PowerShell wraps native stderr in ErrorRecord even when adb succeeds.
    $ErrorActionPreference='Continue'
    $result=& $Adb @AdbArgs 2>&1
    if($LASTEXITCODE -ne 0){throw ($result -join "`n")}
    return ($result -join "`n")
}
Invoke-Adb @('start-server') | Set-Content (Join-Path $runFolder 'adb-server.txt')
foreach($device in $devices) {
    if($Quest -ne 'Both' -and $device.quest -ne $Quest){continue}
    $serial=$device.serial
    if((Invoke-Adb @('-s',$serial,'get-state')).Trim() -ne 'device'){throw "Quest $($device.quest) is not authorized"}
    $actual=(Invoke-Adb @('-s',$serial,'shell','getprop','ro.serialno')).Trim()
    if($actual -ne $serial){throw "Serial mismatch for Quest $($device.quest)"}
    $folder=Join-Path $runFolder $device.quest; New-Item -ItemType Directory -Path $folder | Out-Null
    if($Install) {
        $paths=(Invoke-Adb @('-s',$serial,'shell','pm','path',$package)) -split "`n"
        $bases=@($paths | Where-Object {$_ -match '^package:.*base\.apk\s*$'})
        if($bases.Count -ne 1 -or $paths.Count -ne 1){throw 'Expected one existing base APK; preserve split/absent installations manually before proceeding'}
        $remote=($bases[0] -replace '^package:','').Trim()
        $backup=Join-Path $folder 'before-install.apk'
        $remoteHash=(Invoke-Adb @('-s',$serial,'shell','sha256sum',$remote)).Split(' ')[0].ToLowerInvariant()
        Invoke-Adb @('-s',$serial,'pull',$remote,$backup) | Set-Content (Join-Path $folder 'backup-pull.txt')
        if((Get-FileHash -LiteralPath $backup -Algorithm SHA256).Hash.ToLowerInvariant() -ne $remoteHash){throw 'Installed APK preservation failed'}
        $remoteHash | Set-Content (Join-Path $folder 'before-install.sha256')
        Invoke-Adb @('-s',$serial,'install','--no-incremental','-r',(Resolve-Path -LiteralPath $Apk).Path) | Set-Content (Join-Path $folder 'install.txt')
        $after=(Invoke-Adb @('-s',$serial,'shell','pm','path',$package)).Trim() -replace '^package:',''
        $afterHash=(Invoke-Adb @('-s',$serial,'shell','sha256sum',$after)).Split(' ')[0].ToLowerInvariant()
        $expected=(Get-FileHash -LiteralPath $Apk -Algorithm SHA256).Hash.ToLowerInvariant()
        if($afterHash -ne $expected){throw 'Installed APK hash mismatch'}
        $afterHash | Set-Content (Join-Path $folder 'installed.sha256')
    }
    $profile=[ordered]@{schemaVersion=1;testId=$TestId;stage=$Stage;quest=$device.quest;serial=$serial;
        participant=$device.participant;metaUsername=$device.metaUsername;rosIp=$device.rosIp;rosPort=10000;
        mode=$Mode;room=$Room;autoJoin=[bool]$AutoJoin;armInputs=[bool]$ArmInputs;startPalm=[bool]$StartPalm;
        worldLock=[bool]$WorldLock;showHud=$true}
    $local=Join-Path $folder 'share_input_2x2_profile.json'
    [IO.File]::WriteAllText($local,($profile | ConvertTo-Json),(New-Object Text.UTF8Encoding($false)))
    $remoteFolder="/sdcard/Android/data/$package/files"
    Invoke-Adb @('-s',$serial,'shell','mkdir','-p',$remoteFolder) | Out-Null
    $temporary="$remoteFolder/profile_$([Guid]::NewGuid().ToString('N')).tmp"
    Invoke-Adb @('-s',$serial,'push',$local,$temporary) | Set-Content (Join-Path $folder 'profile-push.txt')
    Invoke-Adb @('-s',$serial,'shell','mv',$temporary,"$remoteFolder/share_input_2x2_profile.json") | Out-Null
    $profileHash=(Invoke-Adb @('-s',$serial,'shell','sha256sum',"$remoteFolder/share_input_2x2_profile.json")).Split(' ')[0]
    if($profileHash.ToLowerInvariant() -ne (Get-FileHash -LiteralPath $local -Algorithm SHA256).Hash.ToLowerInvariant()){throw 'Profile hash mismatch'}
    if($Stop){Invoke-Adb @('-s',$serial,'shell','am','force-stop',$package) | Out-Null}
    if($Launch){
        Invoke-Adb @('-s',$serial,'shell','am','force-stop',$package) | Out-Null
        Invoke-Adb @('-s',$serial,'shell','am','start','-n',"$package/com.unity3d.player.UnityPlayerActivity") | Set-Content (Join-Path $folder 'launch.txt')
    }
    Write-Output "Quest $($device.quest) [$serial] $($device.participant) -> $($device.rosIp):10000; armed=$([bool]$ArmInputs); stage=$Stage"
}
Write-Output "Evidence: $runFolder"
