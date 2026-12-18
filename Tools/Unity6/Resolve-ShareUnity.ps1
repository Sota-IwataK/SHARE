function Resolve-ShareUnity {
    param([string]$UnityEditor = $env:SHARE_UNITY_EDITOR)

    $project = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
    $expected = '6000.5.1f1'
    $revision = '0d9463e84828'
    $versionFile = Get-Content -LiteralPath (Join-Path $project 'ProjectSettings/ProjectVersion.txt')
    if ($versionFile -notcontains "m_EditorVersionWithRevision: $expected ($revision)") {
        throw "Expected ProjectVersion $expected ($revision) in $project"
    }

    $paths = if ($UnityEditor) { @($UnityEditor) } else {
        @((Join-Path $env:USERPROFILE "UnityBuildEditors/$expected/Editor/Unity.exe"),
          (Join-Path $env:ProgramFiles "Unity/Hub/Editor/$expected/Editor/Unity.exe"))
    }
    $editor = $paths | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
    if (!$editor) { throw "Unity $expected is missing. Set SHARE_UNITY_EDITOR to its Unity.exe path." }
    $editor = Get-Item -LiteralPath $editor
    if ($editor.VersionInfo.ProductVersion -ne "${expected}_$revision") {
        throw "Wrong Editor at $($editor.FullName). Expected $expected ($revision)."
    }

    $android = Join-Path $editor.DirectoryName 'Data/PlaybackEngines/AndroidPlayer'
    [pscustomobject]@{
        Project = $project
        Version = $expected
        Revision = $revision
        Editor = $editor.FullName
        Sdk = Join-Path $android 'SDK'
        Ndk = Join-Path $android 'NDK'
        Jdk = Join-Path $android 'OpenJDK'
        Gradle = Join-Path $android 'Tools/gradle'
        Adb = Join-Path $android 'SDK/platform-tools/adb.exe'
    }
}
