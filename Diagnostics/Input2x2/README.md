# SHARE Input 2x2 verification

Build/test ID: `INPUT2X2-20261120_144300`. Use Unity **6000.5.1f1**.

| Quest | Serial | Meta label | Participant | ROS Endpoint |
|---|---|---|---|---|
| A | 340YC10G7L02HH | seki.lab | User1 | 192.168.11.47:10000 |
| B | 340YC10H0807SR | Sir0_y_k | User2 | 192.168.11.18:10000 |

One APK serves both devices. The per-device JSON is placed in the package's external files directory before launch. Missing, invalid or mismatched profiles block the three input channels. Identity/IP/test-ID changes require restarting the app. Profile labels are user-confirmed identities; the installer checks the actual ADB serial. No Meta account lookup is performed.

The default trial room is `SHARE-MR-INPUT2X2-20261120` on both profiles. Photon AppVersion/settings and the Avatar prefab are preserved. The copied scene adds colocation network metadata, so every trial participant must use this common build; the dedicated room keeps earlier scene layouts out of the trial.

`Set-QuestInputProfile.ps1` defaults to **disarmed**, no auto-join and no Palm start. `-Install -Apk <new.apk>` first pulls and verifies the existing installed APK, updates without uninstalling, then verifies the installed SHA256. Existing output folders are preserved. Each run creates a new evidence folder.

From this directory in Windows PowerShell:

```powershell
.\Set-QuestInputProfile.ps1 -Quest Both -Stage T0 -Stop
.\Set-QuestInputProfile.ps1 -Quest A -Stage T1 -Mode Shared -AutoJoin -ArmInputs -StartPalm -Launch
.\Set-QuestInputProfile.ps1 -Quest A -Stage T2 -Stop
.\Set-QuestInputProfile.ps1 -Quest B -Stage T2 -Mode Shared -AutoJoin -ArmInputs -StartPalm -Launch
```

Both PCs must remain receive-only with robot control outputs isolated for transport tests. The Unity PC does not probe or change PC networking; the PC operators verify connectivity.

| Stage | Action | Record on both PCs and both Quests |
|---|---|---|
| T0 | Stop both normal apps | Baseline graph, existing publishers, subscriptions |
| T1 | A only, User1 to .47 | Palm, deliberate open/close, Mecanum ACTIVE and STOP |
| T2 | B only, User2 to .18 | Same three channels |
| T3 | Stop both; A joins, then B joins | Confirm same room, unique IDs, no gap at remote join |
| T4 | Stop both; B joins, then A joins | Reverse order, same checks |
| T5 | Leave/rejoin via English HUD, then ROS Reconnect | New runner, no foreign-topic fallback, gripper resync, STOP before ACTIVE |
| T6 | Compare World Lock off/on with both present | Anchor UUID/epoch/localization, local gate, ROS recalibration, then all three inputs |

Use `-WorldLock` on both profiles for the on trial. This is an optional new MR adapter, not an accepted hardware result. User1 is the preferred physical colocation host, independent of Photon master. Only local alignment readiness gates the local inputs. Creation/load failure stays blocked; use **Retry alignment** after reviewing the logged reason. Any tracking-space/anchor change holds active input until the operator completes the existing ROS calibration and presses **Confirm ROS calibration**. This confirmation does not change or calculate ROS calibration. For off/on comparisons, stop/restart both apps between trials to keep the initial tracking state explicit.

Keep the headset foreground, expose the left palm, intentionally open/close the left pinch, and hold the right-hand activation gesture for the existing 3 seconds, then move and release it. The manual **Palm Start / Stop**, **Arm / Disarm**, **Join Shared**, **Leave Shared**, **Solo**, **ROS Reconnect** buttons use the existing source logic. Do not infer an open/close event rate from an idle hand. A STOP cannot be delivered over a disconnected link; a receiver-side timeout is still required before robot operation.

Logs: `adb -s <serial> logcat -d -v threadtime` (do not clear existing logs), plus `adb -s <serial> pull /sdcard/Android/data/com.DefaultCompany.MRTKv3IRTMRO/files/Input2x2Logs <new-output>`. `[ShareInput] SAMPLE` is emitted once per second and includes test ID, stage, UTC, Participant/role/target, room, endpoint, TCP/ROS2 state, topic/type/local registration, attempts/enqueued/stream writes, rejection reason, open/close counts and ACTIVE/STOP/last four values. Registration requested is not an Endpoint acknowledgement; stream writes are not proof of PC receipt.

Copy `collect_pc_readonly.py` onto each Linux PC first. In its existing ROS shell:

```bash
python3 ~/Downloads/collect_pc_readonly.py --label A --test-id INPUT2X2-20261120_144300 --stage T3 --seconds 30 --out ~/INPUT2X2_T3_A
# PC B: --label B and a new output directory ending _B
```

For coordinated observation, set the same future `--start-utc 2026-11-20T08:00:00Z` on both PCs; replace the example with the actual future UTC time. Graph queries occur before the sampling window. Rates and first-message reads are receive-only subscribers. The script never starts/stops production nodes, changes params/domain/network, or publishes controls. CLI version/QoS failures remain explicit. It captures all three input families, router params, topic info -v, node info and process domains. Missing/no data is **N/A**, never automatically 0 Hz.

Evaluate boundaries separately: A = Quest source/enqueue/stream write; B = user topic received on its PC; C = Router accepted/forwarded; D = actual AMIR consumer subscription. D is BLOCKED while control nodes are intentionally stopped; a temporary logger is not the real AMIR consumer. Save rates/event counts, QoS and node names against the common test/stage/UTC. No overall PASS until both Quests' three streams survive both join orders and reconnect and PC observations confirm delivery.
