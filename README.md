# SHARE Unity 2×2

Install Git LFS before checking out this project. Run `git lfs pull` if the checkout still contains LFS pointer files.

Use **Unity 6.5 / 6000.5.1f1** (`0d9463e84828`), as pinned in `ProjectSettings/ProjectVersion.txt`. Open this worktree in Unity Hub with that Editor, or run the checked launcher in Windows PowerShell.

```powershell
.\Tools\Unity6\Open-ShareUnity.ps1
```

Use `-CheckOnly` to print the resolved Editor and Android paths. For a different installation directory, set `SHARE_UNITY_EDITOR` to the full `Unity.exe` path. For Quest, use the Android Build Support, SDK, NDK, OpenJDK and Gradle bundled with 6000.5.1f1. The input integration build selects these installed tools during the build.

Package versions are locked in `Packages/packages-lock.json`. Keep the embedded ROS-TCP Connector, XRI, Microsoft OpenXR, MRTK compatibility packages, and their `.meta` files with the project. The embedded ROS-TCP Connector takes precedence over its upstream declaration and includes this worktree’s transport fixes. Meta XR Core and MRUK use 209.0.0, Fusion uses 2.0.12, and URP uses 17.5.0.

If a cache rebuild is needed, close Unity and move `Library` to a separate backup path before reopening with 6000.5.1f1. Preserve prior Libraries and APKs for rollback.

The default scene in Build Profiles is `Assets/Scenes/main_input_2x2.unity`. Open that scene in the Editor for 2×2 development. The `ShareInputBuild.BuildAndroid` entry point builds it for Quest and accepts `-shareInputApk <path>` for the output APK.

See [Quest profiles and verification](Diagnostics/Input2x2/README.md) and the [confirmed Quest assignments](evaluation/quest_device_assignments.json).
