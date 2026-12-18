[CmdletBinding()]
param([string]$UnityEditor = $env:SHARE_UNITY_EDITOR, [switch]$CheckOnly)

$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Resolve-ShareUnity.ps1')
$tools = Resolve-ShareUnity -UnityEditor $UnityEditor
if ($CheckOnly) { $tools; return }

# The interactive editor is intentionally visible.
Start-Process -FilePath $tools.Editor -ArgumentList @('-projectPath', ('"' + $tools.Project + '"'))
