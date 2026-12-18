# SHARE

Use **Unity 6.5 / 6000.5.1f1** (`0d9463e84828`), as pinned in `ProjectSettings/ProjectVersion.txt`. Open this worktree in Unity Hub with that Editor, or run the checked launcher in Windows PowerShell.

```powershell
.\Tools\Unity6\Open-ShareUnity.ps1
```

Use `-CheckOnly` to print the resolved Editor and Android paths. For a different installation directory, set `SHARE_UNITY_EDITOR` to the full `Unity.exe` path. For Quest, use the Android Build Support, SDK, NDK, OpenJDK and Gradle bundled with 6000.5.1f1. The input integration build selects these installed tools during the build.

Package versions are locked in `Packages/packages-lock.json`. Keep the embedded ROS-TCP Connector, XRI, Microsoft OpenXR, MRTK compatibility packages, and their `.meta` files with the project. The embedded ROS-TCP Connector takes precedence over its upstream declaration and includes this worktree’s transport fixes. Meta XR Core and MRUK use 209.0.0, Fusion uses 2.0.12, and URP uses 17.5.0.

If a cache rebuild is needed, close Unity and move `Library` to a separate backup path before reopening with 6000.5.1f1. Preserve prior Libraries and APKs for rollback.

Open `Assets/Scenes/main.unity` for the original scene. The 2×2 integration build prepares `Assets/Scenes/main_input_2x2.unity` with the colocation network record. See [Quest profiles and verification](Diagnostics/Input2x2/README.md).
