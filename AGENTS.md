# SHARE workspace notes

## Quest ROS assignments confirmed by the user on 2026-12-18

Use this mapping for future installations. Identify each headset by its ADB serial.

| Quest | ADB serial | Meta username | ROS endpoint | APK |
|---|---|---|---|---|
| A | 340YC10G7L02HH | seki.lab | 192.168.11.47:10000 | SHARE_ROS_47.apk |
| B | 340YC10H0807SR | Sir0_y_k | 192.168.11.18:10000 | SHARE_ROS_18.apk |

Machine-readable mapping: `evaluation/quest_device_assignments.json`.
The Meta usernames are confirmed by the user. In `Sir0_y_k`, `0` is a digit.

Earlier logs and diagnostic profiles contain the previous A=.30 / B=.47 and
A=.47 / B=.30 mappings.
Preserve those historical records; use the current mapping when choosing an APK
or preparing a future diagnostic profile. Meta usernames and Photon Participant
IDs are separate fields; this confirmation does not change User1/User2.

Recording this mapping does not establish which APK is currently installed.
Verify the device serial and installed APK hash when an installation is requested.
