# SHARE-MR：移動台車へのMR表示追従（隔離設計・数値検証）

2026-12-19 JST | DESIGN / OFFLINE REFERENCE ONLY  
基準: [release/unity-2x2 @ d909beeed087c8e6586c0f913e75f97794737f8b](https://github.com/Sota-IwataK/SHARE/commit/d909beeed087c8e6586c0f913e75f97794737f8b)（12月18日正式指定コミット）  
隔離先: experiment/mr-mobile-base-follow-20261219

**正式ブランチ・既存Unityシーン・ROS制御・端末・APKには変更を加えない。** このディレクトリは設計仕様、Python数値参照モデル、CSVのみ。Unity/Quest/ROS/Gazeboでの実装・実機検証は未実施。

## 1. 調査結果と設計の範囲

| 確認した既存実装（基準SHAの固定リンク） | 現状・設計上の意味 |
|---|---|
| [Diagnostics/Input2x2/README.md](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Diagnostics/Input2x2/README.md) | Unity 6000.5.1f1。2 Quest/2 PCを個別Profileで分離。World Lockは任意の新規MR adapterでハードウェア受入未完。アンカー変更後は既存ROS校正を実施して Confirm ROS calibration。Confirmは校正値を計算しない。 |
| [ShareInputWorldLock.cs L16–84](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/ROS/ShareInputWorldLock.cs#L16-L84) | XR OriginをOVRCameraRigのtrackingSpaceの子にしてMRUKを構成。ReadyはConfigured・SpatialOperationsReady・CalibrationConfirmed。generation変更でPauseActive、確認はフラグのみ。 |
| [WorldLockColocationController.cs L39–56](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/PhotonSharedMR/WorldLockColocationController.cs#L39-L56), [L181–245](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/PhotonSharedMR/WorldLockColocationController.cs#L181-L245) | User1優先の空間ホスト（Photon master非依存）、HMD前方にanchor作成・UUID/epoch共有・ローカル局在・MRUK適用。centerEyeとactiveHeadの3cm条件はカメラ整合チェックであり、台車表示の精度証明ではない。anchorはprivateで、現在の局在姿勢を安全に取得する読み取りAPIが必要。 |
| [ShareInputRuntime.cs L95–101](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/ROS/ShareInputRuntime.cs#L95-L101), [ShareInputSession.cs L114–173](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/ROS/ShareInputSession.cs#L114-L173) | 既存のlocal route/endpoint/role/gate/connection epoch、古いACTIVEの拒否と同一経路STOP例外は維持。 |
| [DetectedBottlePoseSubscriber.cs L3038–3103](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/ROS/DetectedBottlePoseSubscriber.cs#L3038-L3103) | frame名部分一致による軸変換＋scale＋固定world offset。台車TFの合成がない。rotationはoptical式のみ。追従版では正規のframe IDと位置・回転一体変換が必要。 |
| [PhotonDetectedBottleBridge.cs L155–205](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/PhotonSharedMR/PhotonDetectedBottleBridge.cs#L155-L205) | bottleのworld pose伝送経路。現行のまま意味を変更しない。必要な場合は隔離したanchor-relative新経路へ。 |
| [OperationRangeVolume.cs L23–40](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/PhotonSharedMR/OperationRangeVolume.cs#L23-L40) | origin_arm等への参照。表示用reachability cloneと制御/判定用originを分離。 |
| [handPosePublisher.cs L628–636](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/ROS/handPosePublisher.cs#L628-L636) | 既存origin相対の手位置を既存frameIdで送信。表示ルート移動で制御座標・物理指令まで変化させてはならない。 |
| [YouBotPosSubscriber.cs](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/ROS/YouBotPosSubscriber.cs), [UpdateYouBotTransform.cs](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/BaseMove/UpdateYouBotTransform.cs) | 旧YouBot用変換・ローカル姿勢更新をAMIRに流用しない。 |

**追加監査：実際のシーンと校正源**

- [main_input_2x2.unity L30339–30362](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scenes/main_input_2x2.unity#L30339-L30362)：既存 `Origin` は位置(0,-0.4,0)、scale(1,1,1.2)。[origin.prefab L96–152](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Prehabs/origin.prefab#L96-L152) はscale(0.05,0.05,0.05)。既存 `Origin/BoundingBox/origin/ReachabilityVolume`、`origin_arm`参照、OperationRangeColliderの親を追従rootに変更してはならない。非一様scaleが剛体変換を破壊する。
- [SelectObject.cs L547–628](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/Calibration/SelectObject.cs#L547-L628)：absolute-scaled EEの校正は手位置・publish確認後にreset relative anchorを送信し、ローカル校正成立を記録。台車のA←Bを得る処理ではない。[handTracking.cs L66–113](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Scripts/handTracking/handTracking.cs#L66-L113) は既存originと世界座標の差分を使うため台車回頭後の制御を今回の追従だけで保証できない。
- [TFSystem.cs L28–55](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Packages/com.unity.robotics.ros-tcp-connector/Runtime/TcpConnector/TFSystem.cs#L28-L55) はframeの末尾名をキーとして扱い、同名末尾frameが衝突し得る。[TFStream.cs L128–159](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Packages/com.unity.robotics.ros-tcp-connector/Runtime/TcpConnector/TFStream.cs#L128-L159) は要求時刻が履歴範囲外でも端点を返す場合がある。既存Unity TF cacheへ2台のTFを無条件に投入しない。
- [amir_irt_mro/setup.py](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/amir_irt_mro/setup.py) に登録された実装はRealSense bottle nodeのみ。 [realsense_bottle_pose_node.py L17–29](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/amir_irt_mro/amir_irt_mro/realsense_bottle_pose_node.py#L17-L29) の既定はcamera_color_optical_frame。再帰tree 10,640件を調査したがAMIR実機のodomノード/launchは確認できない。
- [ShareInputBuild.cs L15–56](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/Assets/Editor/ShareInputBuild.cs#L15-L56) の既存ビルド対象と正式sceneは変更しない。未来の実装は `main_mobile_follow.unity` と別ビルドentryを作り、正式APKを上書きしない。
- リポジトリの[AGENTS.md](https://github.com/Sota-IwataK/SHARE/blob/d909beeed087c8e6586c0f913e75f97794737f8b/AGENTS.md) で指定された12月18日のQuest A/B割当を改訂しない。端末名/Photon participant/robot_idは違う識別子として扱う。

実機のodom topic、TF親子、publisher authority、周期、QoS、reset挙動は未確定。ソース上にTF変換ライブラリが存在しても、実機のTFが成立する証拠ではない。Profileの割当（User1/2の各endpoint）を維持し、同名frameでも異なるロボットとして扱う。

## 2. 座標設計：固定座標と動く座標を分離

### 推奨する論理TFとUnityの表示階層

```mermaid
flowchart TD
    W1["Quest 1 Unity world W1"] --- A["固定の共有空間アンカー A"]
    W2["Quest 2 Unity world W2"] --- A
    A -->|"校正 K1 = A←O1"| O1["ROS odom 1"]
    A -->|"校正 K2 = A←O2"| O2["ROS odom 2"]
    O1 -->|"時刻付き odom←base"| B1["base_link 1（移動）"]
    O2 -->|"時刻付き odom←base"| B2["base_link 2（移動）"]
    B1 --> C1["camera / arm / EE 1"]
    B2 --> C2["camera / arm / EE 2"]
    A --> F["床・机・静止目標"]
    B1 --> M1["RobotVisualRoot 1"]
    B2 --> M2["RobotVisualRoot 2"]
```

図の読み方：
- Aは部屋の定点。World Lockは各Questが同じ定点を見られるようにする。
- O1/O2は独立したオドメトリ座標。AとOの間は校正で結ぶ。台車Bのみ時々刻々動く。
- 台車本体・アーム表示・台車固定の範囲表示はBについて動かす。床・机などはA側に留める。
- これは論理的な変換関係でありROSのTF配信にAを強制追加する指示ではない。

### 変換式

記号：`^X T_Y` は Y 座標の点を X 座標へ変換する剛体変換。列ベクトル、単位m、回転は正規化Quaternion。i=Quest、r=ロボット。実装はSE(3)、今回の数値参照は水平面SE(2)。

校正時刻 t0：

```math
K_r = {}^A T_{O_r} = {}^A T_{B_r}(t_0)\left({}^{O_r}T_{B_r}(t_0)\right)^{-1}
```

描画時刻 t（最新の有効な観測時刻 ts）：

```math
{}^{W_i}T_{B_r}(t_s)={}^{W_i}T_A(t)\,K_r\,{}^{O_r}T_{B_r}(t_s)
```

ロボット固定部位L：

```math
{}^{W_i}T_{L_r}(t_s)={}^{W_i}T_{B_r}(t_s)\,{}^{B_r}T_{L_r}(t_s)
```

Kは「動く台車の現在位置を、部屋のどこから数えるか」の登録。校正時と描画時で同じodomセッションを使う。初期odomが非ゼロでも逆変換で相殺する。A←B(t0)の位置と姿勢を独立した物理観測（台車基準点／既知マーカー＋外部パラメータ等）で取得する必要がある。既存ROS校正のデータがその条件を満たすかは実機・校正源監査後に判断。位置一点のみではyawは決められない。ロボット停止・同時刻ペア・十分な基準点/向き・校正残差確認・担当者承認を要求する。ROS ConfirmだけではKを生成しない。

**座標基底**：ROS REP-103 FLU（x前・y左・z上）からUnity RUF（x右・y上・z前）には p_U=C p_R=(-y,z,x)、R_U=C R_R C^-1（Cは反射を含む直交基底変換）。オプティカル座標は別。ROS側で実TFに基づきodom/baseに統一し、Unity受信境界で位置と回転を一度だけ変換する。Kを計算するA/B/Oも変換後の同じ基底で統一する（異なる手系を直接掛けない）。ROSドライバ独自軸の場合は実測＋仕様で確定する。Unityのscale=1。RobotVisualRootにはmesh原点への固定オフセットを別子に保持。

World LockのMRUKは既にtrackingSpaceを補正する。localAnchorのUnity world poseを「補正後のworldで取得」するか、既に補正された共通基準を親にしてK×odomだけをlocal設定するかを一方に統一する（両方適用しない）。毎フレーム同じ親基準のsnapshotを使用。localAnchor姿勢とHostPosition/Rotationは同一と仮定しない。Aの不連続な変更/再局在時は校正失効、微小な連続補正で再校正ループしないようgenerationと品質を分離。

参考：ROSの[REP-105](https://github.com/ros-infrastructure/rep/blob/master/rep-0105.rst)ではodomは短時間の連続性を持つがドリフトする。mapは長期基準だが補正で飛び得る。mapが実機にあるなら A←map×map←odom×odom←base を別設計で比較できる。map/odomを同時に二重適用しない。空間アンカーはHMD局在補正であり、台車オドメトリのドリフトを観測しない。

### 現行と提案の差

```mermaid
flowchart LR
    subgraph Existing["現行の一部表示"]
        E1["ROS位置"] --> E2["軸変換 + scale + world offset"] --> E3["worldへ表示"]
    end
    subgraph Proposal["追従表示（独立経路）"]
        P1["ROS TF/odom + stamp"] --> P2["frame/ID/時刻検証"]
        P2 --> P3["K × odom←base"]
        P4["World Lock / Anchor snapshot"] --> P5["world←anchor"]
        P3 --> P6["合成"]
        P5 --> P6
        P6 --> P7["台車の表示専用Root"]
        P6 --> P8["観測時刻で環境物体をworldへ"]
    end
```

図の読み方：
- 現行の固定offsetは台車が動くたび変わる外部姿勢を表さない。
- 新経路には時刻付き台車姿勢と校正を入力し、台車表示だけを移動させる。
- RealSenseのボトル点は検出時刻tdのTFで camera→odom→anchor に変換する。置かれている物体を台車Rootの子にしてはならない。把持していると確定した物体のみ、対象ID・時刻・把持関係を明示してEEへ追従。旧表示と二重表示しない。実機把持判定の実装は対象外。
- 台車・アームの実測姿勢と操作者の目標表示は別レイヤー。

## 3. 変更設計（実装候補のみ・現時点では改修しない）

| 層 | 変更箇所と設計 | 根拠・効果 |
|---|---|---|
| ROS PC A/B | 新規 read-only tf2 adapter（パッケージ/実topicはPC監査後に確定）。正本はTF `lookupTransform(odom, base, stamp)`。直接Odometry採用時はheader.frame_id=odom、child_frame_id=対象baseを検証し、TFと同時に混ぜない。base←camera/EEの実TFも監査。 | 既存制御publishやTF ownershipを変更せず実姿勢を得る。 |
| ROS→Unity | 新規候補 `/share/robots/{robot_id}/base_pose_mr` の型付きread-only envelope（推奨：PoseStamped相当 + robot_id・session UUID・sequence・有効flag・共分散/不明表示。ROS-TCP生成メッセージ契約は実装時に確認）。 | frame・時刻・リセット・IDの検証を一本化。topic名は未確定。 |
| World Lock | `WorldLockColocationController` に読み取り専用のanchor pose/UUID/epoch/generation/quality snapshot APIを追加候補。`ShareInputWorldLock` 既存gate変更なし。新しい追従校正とは別状態。 | 既存SHAREの空間ホスト選定を維持し二重補正を防ぐ。 |
| Unity | 新設候補 `Assets/Scripts/MobileBaseFollow/{BasePoseSubscriber,AnchorOdomCalibration,MobileBaseVisualFollower,FollowDiagnostics}.cs`。受信バッファ・K管理・LateUpdateで表示Rootのみ設定。feature flag既定OFF、別実験シーン/room/profile。 | 既存ロボット制御と入力gateを分離し、ロールバック可能。 |
| 台車/アーム | per-robot VisualRootと非操作用の子mesh/範囲可視化を新規配置。既存origin_arm、XR Origin、手追跡、UI、calibration points、操作Collider/判定根を一括reparentしない。 | 表示と制御副作用の分離。 |
| Bottle | 新規時刻付きTF解決経路を検証し、既存 `DetectedBottlePoseSubscriber` の表示出力と並行比較（同じ物体を同時描画しない）。固定world offsetは物理校正・外部パラメータへ置換候補。 | 台車移動後の静止物体の不自然な追従を防ぐ。 |
| Photon | Phase 1: ローカル台車のみ、相手台車表示は未実装。Phase 2: PC/担当Questのpose authority一つずつ、anchor-relative pose + anchor epoch/robot_id/sequence/時刻/qualityを専用roomで共有。受信Questは自端末のworld←Aのみ合成。 | 片方のHMDのworld座標やodom名を相手にそのまま送らない。Master交代でodom authorityを変えない。ネットワークprefab改訂は全参加者同一ビルド。 |

### 2×2分離・失効

```mermaid
stateDiagram-v2
    [*] --> Disabled
    Disabled --> AwaitAlignment: feature ON
    AwaitAlignment --> AwaitCalibration: anchor ready
    AwaitCalibration --> Tracking: synchronized calibration accepted
    Tracking --> Stale: timeout / transport loss
    Tracking --> Invalid: anchor epoch or odom session change
    Stale --> Tracking: short gap and same epoch/session verified
    Stale --> Invalid: long gap or reset unknown
    Invalid --> AwaitAlignment: alignment invalid
    Invalid --> AwaitCalibration: valid anchor but invalid calibration
    AwaitCalibration --> Disabled: feature OFF
    Tracking --> Disabled: feature OFF
    Stale --> Disabled: feature OFF
    Invalid --> Disabled: feature OFF
```

図の読み方：
- 共有アンカーの局在と台車Kの校正の両方を満たすまで正確な追従表示は出さない。
- 異なる robot_id/endpoint/session/epoch のサンプル、非有限値、無効Quaternion、時刻逆転を拒否。受信からの単調時間と源時刻の整合を確認し、PCとQuestの時刻差も記録。
- 暫定試験値：受信無更新 >0.30秒でSTALE（HUDと非表示、暫定値で実機安全閾値ではない）。リセット/変位不連続/長時間断/再局在でINVALID。通信復帰だけで校正有効としない。
- World Lock off/Soloは共有Aを前提にせず、別のローカル基準を明示して新規校正する。共有表示は無効。OFFで既存試験を保持。

初期設計では最新の有効観測を保持（外挿なし）。将来、同期上限が確認できれば短いバッファ内の内挿を検討。フィルタは遅延を増やすため未評価で採用しない。
既存のROS再校正・入力gate・受信側timeoutを置換しない。追従用STALE gateは表示のみ。実験は受信専用かつ実機制御出力隔離。**MR表示が追従しても、既存/palm_poseの座標が自動で正しくなることはない。移動中の操作許可には別途制御変換の監査と安全試験が必要。**

## 4. 実行済みのオフライン数値評価

### 比較と条件

```mermaid
flowchart LR
    GT["独立真値軌道"] --> E["誤差比較"]
    GT --> N["仮想odom: scale/yaw drift/delay"]
    GT -->|"t=0の姿勢だけ"| M1["初期固定表示"]
    N --> M2["K × odom追従"]
    N --> M3["5秒ごとの理想的外部観測補正"]
    M1 --> E
    M2 --> E
    M3 --> E
    E --> O["位置・yaw・0.45m点のRMSE / P95 / Max"]
```

図の読み方：
- 真値と、真値に仮定の誤差を与えたodomを別に用意。推定odom自身を真値にしない。
- 固定表示は理想的にt0だけ合うモデル（現行コード実測と同義ではない）。提案追従は初回のKだけで更新。
- 5秒補正は独立した完全な真値観測が利用できるオラクル参考条件。既存Confirmや実装済み機能ではない。連続補正と遅延が相殺し誤差の順位が逆転し得る。
- 2台・5運動（静止、直進、横移動、旋回、円弧+独立yaw）×4誤差条件×3方式。各試行20秒、20Hz、401サンプル（t=0含む）、両台の初期姿勢・初期odomは異なる。

仮定: 直進/横移動0.05m/s、旋回0.25rad/s、複合は速度0.05m/s・yaw 0.15rad/s。誤差条件は理想、3%並進scale+0.005rad/s yaw bias、固定0.2s遅延、両方。ドリフトは決定論的な感度試験であり実測ノイズモデルではない。各方式を同じ真値で比較。基部位置誤差はEuclidean distance、姿勢誤差はwrapしたyaw絶対差、0.45m点誤差は剛体変換後の点距離（仮想点で実AMIR寸法と断定しない）。実機はSE(3)の四元数角距離を使用。

### 代表結果（Robot A、複合、scale/yaw bias＋200ms遅延）

| 方式 | 基部位置 RMSE (cm) | 位置P95 (cm) | yaw RMSE (deg) | 仮想0.45m点 RMSE (cm) |
|---|---:|---:|---:|---:|
| 固定表示（t0） | 52.24 | 81.34 | 99.30 | 65.69 |
| 初期校正+odom追従 | 1.14 | 2.01 | 1.98 | 1.03 |
| 5秒理想外部観測補正 | 1.03 | 1.72 | 1.09 | 1.31 |

理想条件のodom追従は全軌道・両台で浮動小数精度内の誤差ゼロ。上表では理想補正がyawと基部を改善しても仮想点RMSEを改善しない（位置・回転・遅延の相殺）。「すべて改善」と断言しない。オドメトリ誤差と遅延がなければ式が成立すること、誤差を注入した場合の規模を確認しただけでありQuest実測精度ではない。

### 再現

```sh
cd Diagnostics/MobileBaseMRFollow
python3 simulate.py --test
python3 simulate.py --summary rerun_summary.csv --trace rerun_trace.csv
```

Python 3.10+、標準ライブラリのみ。記録ファイルは排他作成で上書きを拒否。付属 summary.csv は120行（ヘッダ除く、2台×5運動×4条件×3方式）。RMSE/P95/maxの3指標×位置/角度/点。traceは必要時に作るためリポジトリへ置かない。
検証: 10/10 PASS（逆変換・初回校正、90°回転＋横移動、理想追従両台全軌道、yaw wrap、遅延解析値、静止、取り違え検出、理想補正も遅延非ゼロ、固定baseline、CSV形状）。静止・直進・旋回の実測、通信切断・gate動作は未実施。ここでのPASSは数式試験のみ。

## 5. 次の検証：Gazebo→Unity→Quest（まだ未実施）

| ID | 試験 | 記録・合格条件の考え方 |
|---|---|---|
| S01 | 各PC read-only graph | topic type、TF親子、odom session/reset、header stamp、rate/QoS、publisher一意性とbase静的offsetを確定。 |
| S02 | Gazebo/ROS2の真値とodomを別経路取得 | 台車2台・同名frame/異なるendpointまたはnamespace、scene truthをログ。真値を推定器に渡さない（oracle試験を除く）。 |
| S03 | Unity EditMode数式 | +X,+Y,+Z, ±90°/180°、初期odom非ゼロ、非原点・反射変換・Quaternion・異なるmesh原点。理想誤差1e-5m/0.01deg以下を数値試験の暫定閾値。 |
| S04 | PlayMode | 静止、直進、横移動、旋回、往復、複合、異なる方向の2台。床/机/静止ボトルは不変。別台車・腕・手・XR Originへの副作用0。 |
| S05 | Fault injection | delay 0/50/100/200/500ms、loss 0/5/20%、順序逆転、pause、再接続、odom reset、UUID/epoch change、片方だけ通信断。STALE/INVALIDを記録し古いpose/違うロボットのposeを表示しない。 |
| S06 | 受信専用Quest A/B | 同一anchor、逆join順、master交代、World Lock off/on・再局在、2台が相手と逆方向へ。独立truthマーカー/外部計測と映像でMR誤差を比較。旧gate・STOP/ACTIVE・既存calibrationの回帰はInput2x2規定どおり。 |
| S07 | 精度評価 | 各軌道・台車・条件で複数反復（候補10回以上）、位置・姿勢・部位のRMSE/P95/max、時間/距離別ドリフト、表示有効率、古いデータ拒否数、停止後残留、復帰時間、処理遅延、HMD間同一点誤差。 |

S01の例（実機では実topicを確認してから）: `ros2 topic list -t`, `ros2 topic info -v <候補>`, `ros2 topic echo --once <odom候補>`, `ros2 run tf2_ros tf2_echo <odom> <base>`。実行は担当者の既存ROS shell、受信専用、制御出力隔離。実機運転・launch・設定変更はしない。

受入の例：通信品質正常時に固定表示より位置/姿勢RMSEが小さく、静止誤差を悪化させず、誤配信・無効時の表示0。物理作業用の誤差閾値は用途（把持/到達範囲/表示）と独立測定から設定する。例えば位置3cmやyaw3degはユーザー合意前に実機合格条件としない。部位誤差は距離依存。長距離走行は独立外部観測も必要。

## 6. 3視点レビュー・リスク

| 視点 | リスク／矛盾 | 対策・残条件 |
|---|---|---|
| 正確性 | 空間アンカーがodomドリフトも補正するとの誤解 | 固定アンカーはHMD側のみ。外部台車観測なしに長期絶対誤差を保証しない。 |
| 正確性 | 初期位置だけ校正してyaw不明、座標基底反転、MRUK二重補正 | 6DoF登録と残差、軸回転単体試験、唯一の合成経路。 |
| 利用者 | 追従して見えるため移動後の制御も正しいと思う | 表示-onlyと明示、STALE非表示、実機入力を隔離、操作系は別ゲートで評価。 |
| リスク | 静止物体を台車の子にすると台車と一緒に動く | 検出stampでTF解決、環境物体はanchor側、heldのみ根拠付き。 |
| リスク | 2台のframe名/endpoint/anchor epochを取り違える | typed identityと校正キー、順序・epoch検証、片側fault注入。 |
| リスク | 遅延・スリップ・再起動で見かけの追従がズレる | age監視、reset検出、誤差budget・独立GT、強制再校正。 |

判断：短距離の表示追従検証として初回校正+odomは合理的。長時間の絶対位置保証や精密把持へのそのまま導入は反対。独立外部観測と制御座標の検証が欠けている。

## 7. Codexへの実装依頼（次工程・未実行）

```text
目的: SHAREの隔離ブランチ experiment/mr-mobile-base-follow-20261219 を基準に、
移動台車のMR表示だけを追従させる実験を構築する。まず現状のgit/AGENTS/Unity/ROS workspaceと
本仕様を確認し、release/unity-2x2 は読み取りのみ・merge/push先にしない。
S01: 実機を操作せず PC A/B のROS graph/TF/odom/frame stamp/QoSをread-onlyで採取。
実トピックが存在しない場合はBLOCKEDとし仮定topicを本番と断定しない。
S03: Unity SE(3)変換、FLU↔RUF、非ゼロ初期姿勢、異なるrobot ID/epochの拒否をEditModeで実装・検証。
S04/05: 新規表示専用Root（単位scale・既存Originの外）とanchor snapshot、校正K、購読とstale/invalid管理を別シーン/profile、
feature flag既定OFFで作る。既存制御・ROS input gate・アンカー動作・正式scene/APKは変更禁止。
まずGazebo/合成データのみ。Quest検証前に出力隔離を確認。正式ブランチへの導入は行わない。
変更箇所・理由・効果、再現コマンド、全テスト結果、未実施の条件、commitを報告。
```

参考原文:
- [ROS REP-105](https://github.com/ros-infrastructure/rep/blob/master/rep-0105.rst) — map/odom/base_link意味とマルチロボットframe分離
- [ROS REP-103](https://github.com/ros-infrastructure/rep/blob/master/rep-0103.rst) — 軸・単位・光学frame
- [ROS2 Humble Odometry.msg](https://github.com/ros2/common_interfaces/blob/humble/nav_msgs/msg/Odometry.msg) — pose親frame、twist子frame
- [Unity ROSGeometry](https://github.com/Unity-Technologies/ROS-TCP-Connector/blob/main/ROSGeometry.md) — 位置と回転の基底変換

完了条件: 公式SHA固定・隔離差分のみ・設計図と具体変更候補・再現可能な数値評価・レビュー・残課題明示。実装完了/ハードウェア受入とは独立。
