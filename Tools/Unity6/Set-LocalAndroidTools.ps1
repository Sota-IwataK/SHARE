[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$BackupPath, [switch]$Restore)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Resolve-ShareUnity.ps1')
if (Get-Process Unity -ErrorAction SilentlyContinue) {
    throw 'Close Unity before changing Editor preferences.'
}

$settings = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Unity Technologies\Unity Editor 5.x', $true)
if ($null -eq $settings) { throw 'Unity Editor preferences are unavailable.' }
$prefixes = @('SdkUseEmbedded','NdkUseEmbedded','JdkUseEmbedded','GradleUseEmbedded')
$names = foreach ($prefix in $prefixes) {
    $matches = @($settings.GetValueNames() | Where-Object { $_ -match ('^' + $prefix + '_h[0-9]+$') })
    if ($matches.Count -ne 1 -or $settings.GetValueKind($matches[0]) -ne 'DWord') {
        throw "Missing or ambiguous $prefix Editor preference."
    }
    $matches[0]
}

if ($Restore) {
    $backup = Get-Content -LiteralPath $BackupPath -Raw | ConvertFrom-Json
    if (@(Compare-Object $names @($backup.values.name)).Count -ne 0) {
        throw 'Backup does not match the Android tool preferences on this machine.'
    }
    foreach ($item in $backup.values) {
        $settings.SetValue([string]$item.name, [int]$item.value, [Microsoft.Win32.RegistryValueKind]::DWord)
        if ($settings.GetValue($item.name) -ne [int]$item.value) { throw "Failed to restore $($item.name)" }
    }
    return
}

$tools = Resolve-ShareUnity
$requiredFiles = @(
    $tools.Adb
    (Join-Path $tools.Sdk 'platforms/android-32/android.jar')
    (Join-Path $tools.Ndk 'source.properties')
    (Join-Path $tools.Jdk 'bin/java.exe')
    (Join-Path $tools.Gradle 'lib/gradle-launcher-9.1.0.jar')
)
foreach ($path in $requiredFiles) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Required installed Android tool is missing: $path" }
}

$backup = [ordered]@{
    editor = $tools.Editor
    utc = (Get-Date).ToUniversalTime().ToString('o')
    scope = 'Current user Unity Editor External Tools preferences'
    values = @($names | ForEach-Object { @{name = $_; value = $settings.GetValue($_)} })
}
$stream = [IO.File]::Open([IO.Path]::GetFullPath($BackupPath), [IO.FileMode]::CreateNew)
$writer = New-Object IO.StreamWriter($stream)
try { $writer.WriteLine(($backup | ConvertTo-Json -Depth 4)) } finally { $writer.Dispose() }

try {
    foreach ($name in $names) {
        $settings.SetValue($name, 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        if ($settings.GetValue($name) -ne 1) { throw "Failed to select bundled tools: $name" }
    }
} catch {
    foreach ($item in $backup.values) {
        $settings.SetValue([string]$item.name, [int]$item.value, [Microsoft.Win32.RegistryValueKind]::DWord)
    }
    throw
}
$tools
