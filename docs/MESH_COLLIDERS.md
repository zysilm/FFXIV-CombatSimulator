# 角色网格碰撞（Exact character & mount collision）——分析、设计与实现

状态：**已实现，未在游戏里看过**（2026-11-29）。库 AdvancedRagdoll 0.1.0-beta.6（未发布）+ 插件；离线结果见 §4。界面：Ragdoll 页签 → Mounts & NPCs → “Exact character & mount collision”，默认关。

要解决的问题（用户，2026-11-29）：骑乘中死亡时坐骑和骑手都变成布娃娃，骑手应当能趴在 / 被托在坐骑身上（例如向前倒在长脖子上）；现在骑手直接穿过坐骑掉到地上。

用户已定的约束：

- 用网格碰撞，**一个选项（开 / 关），默认关**；不分精度档位，不用凸包近似。
- 精度要和“Exact ground collision”（真实碰撞网格地面）同级：**三角形级**。只有在开销需要时才减面，而且不能看得出形状变了。
- 架构干净：通用机制，不给坐骑开特例；重写就删旧路径（现有 “Accurate” 快照路径被取代，不并存）。

---

## 1. 录制分析（`20261129-085533`，骑手 `-002-player-1001D878`，坐骑 `-001-npc-E0000000`）

工具：`scratchpad/mountan`（只读，链接库的录制读取源码；从骑手的 BodyStates 取骑手身体和坐骑碰撞体的**真实**刚体位姿，按库的 `BuildBoneCollision` 算法复原每个胶囊的半径 / 半长，与录制里的刚体中心逐一匹配，误差 0.0 mm）。

### 1.1 骑手看到的坐骑碰撞体

- 设置：`NpcCollisionActive=true`、`RagdollNpcCollisionMode=0`（Fast，骨骼胶囊）、`AutoSize=true`。坐骑 `0x18B499CD070`（ModelChara 2298，模型类型 3）在骑手的 `extraCollisionProvider` 列表里（日志 `inExtraColliders=yes` 属实）。
- 坐骑骨架 42 根骨；合格骨段（模型空间长 ≥ 5 cm）**38 段**，上限 24 → **丢掉 14 段**：`j_kosi→j_asi_a_l/r`、`j_ude_a→j_ude_b`（左右）、`n_tank→n_pipe`（左右，鞍座两侧竖着的那两段，y 66.4–67.2）、`j_ude_b→j_ude_c`（左右）、`j_foot→j_tuma`（左右）、三段 `n_kaka`、以及 **`n_hara→n_mount`（鞍座 / 骑乘挂点那一段）**。
- 留下的 24 个胶囊半径 0.28–0.44 m（自动尺寸按骨骼密度估），覆盖 y 63.97–67.1。
- 骑手刚体 91 个（主要身体 69 个，含软组织），根在 `n_mount`（y 66.65），骨盆 `j_kosi` 中心 y 67.33。

### 1.2 骑手相对这些碰撞体怎么动

| t (s) | 骨盆 y | 骨盆 vy | 骨盆离最近坐骑胶囊 | 主要身体最深穿透 |
| --- | --- | --- | --- | --- |
| 0.00 | 67.330 | 0.00 | 56.4 cm（`n_pipe→n_pipe_c_l`） | 无（最小间隙 9.1 cm） |
| 0.32 | 66.922 | −2.69 | 25.7 cm | 无 |
| 0.50 | 66.369 | −3.87 | 4.5 cm（`j_sebo→j_ude_a_l`） | 无 |
| 0.57 | 66.102 | −3.68 | 3.9 cm | 4.7 cm（上臂 vs `j_sebo→j_ude_a_r`） |
| 0.64 | 65.868 | −3.45 | 1.0 cm（`n_root→n_hara` 中柱） | 16.2 cm（小软组织体 vs 中柱） |
| 0.85 | 64.836 | −6.03 | 20.3 cm | 3.9 cm |
| 1.07 | 64.111 | +0.36 | 40.7 cm | 无（落地） |
| ≥1.6 | 64.074 | 0 | 61 cm | 无（静止，离地 10 cm） |

（地面 y 63.97。）骨盆从鞍座高度**几乎垂直地自由落下**，贴着中柱胶囊侧面滑过（水平漂移约 1.2 m），1.0 s 落地后静止。

### 1.3 坐骑自己的布娃娃

- 25 个刚体（通用骨架 `gen_*`），与骑手同一帧（第 2 帧）启动物理；0.2 s 内整体上抬约 18 cm（启动抬升），之后**一直站着不动**，约 1 s 就静止（全程只走了 251 个固定步）。没有在骑手身下塌掉。
- **碰撞体跟的是动画，不是坐骑的布娃娃**：骑手每帧读到的坐骑骨架（`ColliderFrame`）与坐骑控制器同一帧开头读到的骨架（`FrameIn`，写回之前）逐位相同；与坐骑布娃娃写回的姿态（`PoseOut`）在 `j_kosi` 处差 **12–20 cm**，而且随坐骑的待机动画上下起伏（动画姿态 y 65.97–66.04，布娃娃姿态恒为 66.146）。即：骑手的物理世界里，坐骑表面比屏幕上看到的坐骑低十几厘米，还在“呼吸”。

### 1.4 四个成因的结论

| 成因 | 结论 | 依据 |
| --- | --- | --- |
| (a) 覆盖缺口（24 段上限 / 缺骨） | **成立，主因** | 鞍座段 `n_hara→n_mount` 和鞍座两侧 `n_tank→n_pipe` 被上限丢掉；骑手骨盆下方 56 cm 内没有任何碰撞体。即使不丢，`n_mount` 那段是一根 r 0.3 m 的圆头胶囊，顶端约 y 66.95，比骨盆底低约 25 cm，骑手也会先掉下去再从圆头上滑走——胶囊表示不了“座位”和“长脖子”。 |
| (b) 软接触材质 | **次要，确实存在** | 0.5–0.9 s 骑手以 3–6 m/s 擦过坐骑时，主要身体被允许穿透 4–16 cm（恢复速度上限 0.12 m/s、弹簧 (8, 3)）。更关键的是摩擦 ≤ 0.28：坡度超过 atan(0.28) ≈ 15.6° 的表面就托不住，向前趴在倾斜的脖子上会滑下来。 |
| (c) 起始重叠 | **不成立（对胶囊而言）** | 第 0 步主要身体与坐骑胶囊最小间隙 +9.1 cm，没有重叠。换成真实网格后大腿夹着坐骑身体，起始重叠几乎必然出现，所以设计里仍要处理（§3.4）。 |
| (d) 其他 | **成立：碰撞体跟动画不跟布娃娃** | 见 §1.3，12–20 cm 的偏差；坐骑若真的倒下，偏差就是整个坐骑高度。坐骑自己塌掉：**不成立**（它站着不动）。另外：碰撞体每帧只按动画差分出的速度再经 `SoftenNpcTraversalKinematicVelocity` 削到向下 ≤ 0.75 m/s，对一个正在倒下的布娃娃坐骑来说速度是错的。 |

---

## 2. 现有代码里相关的事实（库 `C:\PROJECT\AdvancedRagdoll`，0.1.0-beta.5）

- **其他角色的碰撞体**：`Ragdoll.Colliders.cs`。`BuildCharacterCollision` → Mesh 模式走 `BuildMeshCollision`（失败退回胶囊），否则 `CharacterColliders.BuildBoneCollision`（每段一个运动学胶囊，最多 24 段；轻量模式 3 段）。每帧 `Ragdoll.Stepping.cs` `TrackCharacterColliders` 读骨架、摆胶囊；`MoveKinematicBody` 有死区（1 mm / 0.6°）和瞬移判定（> 60 m/s）。
- **现有 “Accurate”（Mesh）**：激活时由 `IMeshSource.TryCollectActorTriangles` 把渲染模型按**当时姿态**蒙皮成一个三角汤（插件里上限 **8000 三角形**，超出截断），建成**一个**运动学网格体，之后每帧**只跟角色根**（不跟骨骼）；单面（插件已把模型绕序反过来对上 BEPU 的正面，`FfxivMeshSource.Mdl.cs:379`）。不参与 reach 门控、尸体穿行、攻击挥击。即：坐骑倒下 / 动起来，这个网格都不动。
- **接触材质**：`Ragdoll.cs` `RagdollNarrowPhaseCallbacks.ConfigureContactManifold`。其他角色的运动学碰撞体 = 软材质（0.12 m/s，(8, 3)，摩擦 ≤ 0.28）；地面 / 静态 = 默认（2 m/s，(30, 1)，摩擦 = 设置值）。
- **起始重叠**：`Rig/StartOverlapAllowance.cs`，只在动态–动态分支调用，且只在模拟的第 1 步登记重叠深度（“只阻止变深，不推开；分开后失效”）。
- **真实地面**：`Ragdoll.Ground.cs` `TryAddExactGround`：游戏碰撞三角形，两种绕序各加一份，静态 BEPU `Mesh`，只给玩家自己的布娃娃（敌人 / 队友用采样网格，避免多人同时死亡的开销），默认材质。
- **已经有的、可以直接复用的网格零件**：
  - `IMeshSource.CaptureRenderedGeometry`（插件 `FfxivMeshSource.RenderedGeometry.cs`）：所有可见模型 LOD0、当前姿态、带每顶点骨骼权重、形态键 / 属性掩码 / Penumbra / 跨种族 PBD；**非人形（坐骑、怪物）也能用**（人形才过滤槽位）。库侧上限 10 万源三角形。
  - `BodyMeshPartitioner.Partition`（`MeshVolume/BodyMeshGeometry.cs`）：按权重把每个三角形**在等权边界处精确裁开**分给各骨骼（不是“按主导权重整块分”），面积不丢、无锯齿。
  - `FrozenMeshGeometryCache`：骨骼局部的冻结表面，跨激活复用；后台减面队列 `MeshLodBuildQueue` / `MeshCollisionLod`（界面上的 Mesh LOD，默认 5.5 mm 误差上限，按采样验证最大表面误差）。
  - `WeaponContactSurfaces`（`Ragdoll.WeaponContactMesh.cs`）：每个骨骼一块运动学网格“双胞胎”，每步按骨骼姿态摆放并带刚体速度——正是本设计需要的运行时形态，只是姿态来源是自己的刚体。

### 2.1 BEPU 网格的单面性（实测，`scratchpad/bepu`）

- 单面确认：BEPU 三角形只从 `(B−A)×(C−A)` 的**反方向**一侧挡物体（从法线一侧落下的球直接穿过，从另一侧的被挡住）。
- 渲染模型绕序：骑手录制里冻结身体表面（`CaptureRenderedGeometry` + 切分）按面积 **95.6 %** 的三角形 `(B−A)×(C−A)` 朝外（0.692 m² 对 0.032 m²，朝内的是凹处）。所以要像现有 Accurate 路径那样**反转绕序**才是 BEPU 的“外侧为正面”。
- 闭合盒子三种做法（胶囊：完全在内 / 横跨顶面 / 从上方落下）：
  - 单面、正面朝外：在内的**自己掉出来**（背面不碰撞）、横跨顶面的被**推到顶上**、落下的被托住。← 期望的行为
  - 单面、正面朝内（绕序反了）：三个全部穿过。
  - 双面（地面和自身网格体的做法）：落下的托住，但在内的和横跨的都**漏下去**了（原因没查到底，推测是正反两份三角形在 BEPU 的网格接触精简里互相抵消）。
- 建树开销（同机）：8 000 三角形分成 42 块约 8 ms，2 万约 24 ms，4 万约 34 ms（随机三角汤，偏悲观）。
- 每帧开销：42 块共 3.2 万三角形的运动学网格每帧摆放 + `UpdateBounds` 约 1.3 ms（网格的包围盒要遍历全部三角形，约 40 ns / 三角形）；这是“全部块都在动”的上界，静止的块走死区不更新。

---

## 3. 实现（库 0.1.0-beta.6 + 插件）

### 3.1 选项与界面

- Ragdoll 页签 → 折叠栏 **Mounts & NPCs** → 勾选 **“Exact character & mount collision”**（始终显示、不缩进；“Enable NPC Collision” 没勾时变灰不可点），取代原来的下拉 “Collision shape”（Fast / Accurate）。帮助文字：关 = 每根骨骼一个胶囊；开 = 你自己倒下的身体碰到周围角色（坐骑、敌人、队友）画出来的模型，三角形对三角形，跟着它们的骨骼动；敌人和队友的尸体仍用胶囊；下一次布娃娃生效；默认关。`NpcCollisionModeLabels` 已删。
- 和 “Ragdoll the mount on mounted death” 同在 Mounts & NPCs 一栏，但依赖 “Enable NPC Collision”：这是“布娃娃碰到别的角色”的通用机制，坐骑只是其中一个角色；库在 `NpcCollisionActive` 关时不建任何角色碰撞体。
- 存储沿用 `Configuration.RagdollNpcCollisionMode`（`BoneCapsule = 0` = 关，`Mesh = 2` = 开），不需要迁移；库按名字记录设置，旧录制照常读。默认（新装、Reset All to Defaults）= 关：迁移链 `MigrateNpcCollisionMeshDefault` → `MigrateNpcCollisionConvexHullDefault` 新装最终落在 BoneCapsule（前者的注释已改正，行为不变）。保存值为 `Mesh`（选过 Accurate）的配置显示为开，走新路径（协调者裁决 2）。
- 日志：`MountCollision:` 行的 `mode=` 改为 `exactCharacterCollision=on/off`；新增 `MeshColliders:` 行（见 §3.5）；`FrameCost:` 行在 physics 后面多了 `of it mesh pieces X ms for N piece steps`。

### 3.2 几何：渲染模型 → 按骨骼精确切分的骨骼局部三角网格

- 捕获（库 `Ragdoll.MeshCache.cs` `MeshVolumes.CaptureCharacterSurface`）：`IMeshSource.CaptureRenderedGeometry`（插件现成的，LOD0、当前姿态、形态键 / 属性 / Penumbra / PBD，非人形也能用；上限 10 万源三角形）→ 每个影响落在它自己的骨骼上（不折叠到布娃娃的区域）→ `BodyMeshPartitioner.Partition`（三角形在权重相等处精确裁开）→ `FrozenMeshGeometryCache`（骨骼局部，区域名 = 骨骼名）。
- 每次激活都向网格源要（`ProvideBodySurface(..., BodySurfaceUse.CharacterCollider = 2, ...)`，录制写成 `MeshProduct "bodySurface"` use 2，回放照答）；网格源运行的捕获在库里按（角色地址、EntityId、ModelIdentity）缓存，主控制器跨激活保留，LRU 8 个。重绘（ModelIdentity 变）就重新捕获。
- 减面：只用界面上的 Mesh LOD（`RagdollMeshCollisionLod` / 默认 5.5 mm），缓存第一次交出时排后台队列，之后每次取用前收已完成的；没好之前用全精度。每块的碰撞几何经 `TryGetCollisionGeometry` 取（录制写成 `collisionGeometry`）。
- 预热：插件 `MountRagdolls.PrewarmMountCollision`（每个 framework tick，在“战斗未开始就 return”之前）在玩家骑乘、选项开、NPC Collision 开、玩家布娃娃未激活时，让玩家的控制器 `PrewarmCharacterCollider(mount)` 捕获一次。
- 绕序：渲染模型 `(B−A)×(C−A)` 朝外（按面积 95.6 %），BEPU 只从反方向挡 → 建形状时每个三角形反转（`MeshVolume/OutwardMesh.cs`）。全部单面（协调者裁决 3）。

### 3.3 运行时：“块”（piece）——每根骨骼一个运动学体

- 其他角色的碰撞体统一成块：`NpcBoneStatic` 要么是胶囊骨段（关时，原样），要么 `IsMeshPiece`（这根骨骼的网格，原点 = 骨骼原点）。`NpcCollisionState.MeshPieces` 标记网格角色。停放、reach 门控、挥击冲量、移除、`AddLiveCollider`、穿行鬼影都走同一套块的代码；旧的 `IsMesh` / `MeshHandle` / 整网格跟根路径已删。轻量模式（尸群）只在胶囊骨段里挑，网格角色的块全部保留（网格块只出现在玩家自己的布娃娃里）。尸体穿行不从网格块取穿行胶囊（与旧 Accurate 相同）。
- **按速度驱动，不瞬移**（实现时测出来的）：每帧只算出块的目标位姿（`SetMeshPieceTarget`，死区 / 停放 / >1 m 瞬移仍然直接放置）；每个固定步之前（`StepPhysicsSimulation` → `CharacterColliders.SyncMeshPieces`）给块“这一步正好到目标”的线速度 / 角速度。原因：BEPU 会按速度把运动学体再推一步，每帧先瞬移到目标再给差分速度，等于块比目标超前一步；运动一停，块就向上跳回一步（下沉 2 m/s 时约 3.3 cm），压在上面的细肢体中心被跳到单面网格的背面，从此穿过去。改成速度驱动后，`mount-driven-by-ragdoll` 场景里手臂穿入从 6 个降到 0。胶囊骨段不变（关时逐位相同）。
- **姿态公告板**（`Hosting/RagdollPoseBoard.cs`，宿主共享；插件是 `FfxivRagdollHost.PoseBoard`，所有控制器同一个）：每个布娃娃写回后 `Publish`（根变换 + 身体骨架模型姿态），停用时 `Withdraw`。网格块读角色骨架时先读公告板，有就用那个布娃娃写的姿态（最多晚一帧），否则用游戏骨架。读公告板写成 `PoseBoardRead` 记录（新记录类型 75，不升格式版本），回放照答。只用于网格块（协调者裁决 4）；胶囊的同一问题见 §7。
- 速度：动画驱动的角色仍削速度（`SoftenNpcTraversalKinematicVelocity`），布娃娃驱动的不削。

### 3.4 接触（只作用于网格块）

- 材质（`RagdollNarrowPhaseCallbacks.ConfigureContactManifold`，`IsMeshPieceContact`）：支撑面 = 地面材质（2 m/s、(30, 1)、摩擦 = 设置值）；在动的动画块 = 原来的软材质。支撑面 = 布娃娃驱动角色的全部块，或动画角色里静止的块（目标速度 < 0.25 m/s 进入、> 0.5 m/s 退出）。按驱动方式，不按“是不是坐骑”。
- 起始重叠：`StartOverlapAllowance` 用到“骑手刚体 × 网格块”，并加 `MarkNew`：后来才建的块，它所在的配对在它的第一步登记重叠深度（规则不变：只阻止变深，分开后失效）。
- 推测余量：`AllowContactGeneration` 里“刚体 × 网格块”这一对抬到 0.12 m（`Ragdoll.MeshPieceSpeculativeMargin`）。没有用连续检测：测试里零厚度单层板在 5.4 / 7 m/s 撞击下没有刚体留在板下面（瞬时最深 7 cm，见 §4.1）。

### 3.5 范围、预算、日志

- 只给本地玩家自己的布娃娃（`targetIsLocalPlayer`，与真实地面同规则；协调者裁决 1）。
- 预算：一个角色减面后 ≤ 2 万碰撞面，一个布娃娃合计 ≤ 6 万（`Ragdoll.MeshPieceActorBudget` / `MeshPieceTotalBudget`）；超出、模型读不出（0 面或 > 10 万源面）、骨架上没有面的角色用胶囊骨段，日志写明。
- 实测（这次的坐骑 ModelChara 2298，`chara/monster/m0507/obj/body/b0001/model/m0507b0001.mdl`，离线）：9 992 源面 → 切分后 10 624 面、36 块；捕获 92 ms（在游戏里由预热在骑乘时付掉），建 36 个 BEPU 网格约 44 ms（在死亡那一帧付；同机测试）。
- `MeshColliders:` 日志：`captured 0x…: N bone regions, M source faces -> K faces, T ms`；每个角色一行 `pieces=N tris=source/collision build=T ms[, posed by its ragdoll]`，或用胶囊的原因。

### 3.6 已删除

- 库：`BuildMeshCollision`、`TryCreateMeshShape`、`NpcCollisionState.IsMesh / MeshHandle / MeshShapeIndex` 及全部 `IsMesh` 分支、跟根的整网格位姿读取（`PosePurpose.ColliderMeshRoot`、`ActorSite.ColliderMesh` 只留枚举值供旧录制）、`IMeshSource.TryCollectActorTriangles`（三处实现）、录制的 `actorMesh` 三角形记录。
- 插件：`FfxivMeshSource.TryCollectActorTriangles`、8000 三角形上限、`AppendSkinnedMdlTriangles` 及其两层辅助（只为它服务）、`NpcCollisionModeLabels` 和下拉。
- 回放工具：整网格的回答路径（`ColliderMeshRoot`、`ColliderMesh` 位置、`actorTriangles` 标签比较）；用了旧整网格的录制明确拒绝（“uses the retired whole-mesh collider”）。

## 4. 验证结果（2026-11-29，离线）

### 4.1 库测试 `tests/MeshColliders`（新，已加进 CI 矩阵）

合成坐骑（闭合盒子蒙皮到身体、35° 长脖子、四条腿），人形骑手是本地玩家。9 / 9 通过：

| 场景 | 结果 |
| --- | --- |
| seated-mesh | 骨盆停在背上 1.605（背面 1.5），最低 1.605；第一秒最大刚体速度 0.73 m/s；没有刚体中心进入坐骑 > 3 cm；模型捕获 1 次 |
| seated-capsules（对照） | 骨盆 1.413，7 个刚体中心进入坐骑（同一骑手用胶囊坐不住） |
| slump-onto-neck | 上身趴在脖子上（spine_c y 1.687、z 0.660），最后 3 s 移动 0.0 cm，1.85 m/s，无穿入 |
| mount-driven-by-ragdoll | 公告板驱动：脖子 1 s 放下 45°，再整体 2 m/s 下沉 1 m（动画骨架不动）：骨盆跟到 0.605（新背面 0.5），无穿入，最大 4.8 m/s |
| forearm-starts-inside | 前臂和手整个在坐骑体内起步：2.09 m/s，骑手仍坐着（1.624） |
| thin-plate 1.5 m / 2.5 m | 零厚度单层板，5.4 / 7 m/s 落下：结束时没有刚体在板下（最低 1.013），撞击瞬间最深 7 cm |
| thin-plate-back-face | 背面朝上：穿过（单面，记录在案） |
| partition-and-pose | 6 块 = 6 根有蒙皮的骨骼；1152 个渲染三角形全部在块里、不重不漏；3456 个块顶点都在渲染表面上 |

“进入”= 刚体中心在盒子里超过 3 cm（起步就扎进表面几厘米的身体可以保持那个深度；一个每帧移动 3 cm 的表面比压在上面的东西早一帧）。

既有库测试（这一版的源码）：BoneNameLiterals、BoundedMeshContacts、CollapseGolden（24 逐位相同）、ContactGolden（10 逐位相同）、HairPhysics、JointTension、LibrarySample、MeshDeformation、MeshDispatcher、MeshLod、MeshVolume、RagdollRecording、RagdollTrigger、RetainedGarments、SurfaceQueries、WeaponBodyMesh、WeaponDropGolden（4 逐位相同）、WeaponRelease、WorldPhysics 全过；MeshStress 失败（`guarded_blowup`，与改动前相同，PROJECT_LOG §5 已记）。

### 4.2 回放（插件 `Tests/RagdollReplay`，公开版构建，库 0.1.0-beta.6 本地包）

- 关（录制时就是 Fast）的 65 份：**65 / 65 逐位相同**，与改动前完全同一批。
- 录制时开着旧 Accurate 的 32 份（2026-11-14 的 3 版录制）：旧整网格已删，这些录制不能再回放（明确拒绝）。改动前它们是逐位相同的 32 份；标准集因此从 97 份变成 65 份可回放（见 §7）。
- 5 份私有模块录制（含这次的两份）：公开版本来就不回放，前后一样。
- `--synthetic-colliders`（新产物：use 2 的身体表面、每块的碰撞几何、公告板读取）：两份玩家录制两次回放逐位相同（输入也相同）。

### 4.3 用这对录制 A/B（`--what-if recorded --start-at 100 --recorded-dt --colliders --board <坐骑录制> --sqpack <游戏数据> --mesh off|on --allow-private`）

坐骑网格离线从游戏数据重建（ModelChara 2298 → m0507b0001.mdl，按录制里坐骑骨架的参考姿态蒙皮到它每帧的姿态）；其他角色（3 个敌人）按录制每帧读到的骨架恢复（离线没有它们的模型，开的时候走胶囊，日志写明）。

| | 关（Fast，重现录制） | 开 |
| --- | --- | --- |
| 骨盆离地（起始 3.36 m） | 0.5 s 2.01 → 1.0 s 0.17 → 结束 **0.106 m**（录制里是 0.10 m） | 0.5 s 3.08 → **结束 3.036 m**（坐在坐骑上） |
| 第一秒最大刚体速度（不含软组织 / 布 / 头发） | 10.33 m/s（砸到地上） | **4.95 m/s** |
| 刚体中心进入坐骑模型最深 | 19.0 cm（j_sebo_a，0.51 s，掉下来时穿过） | **7.4 cm**（j_asi_d_r，0.06 s，就是起步时脚在坐骑里的那一点） |
| 公告板 | — | 1689 / 1689 次读到坐骑布娃娃写的姿态 |
| 静止 | 一直在算到录制结束（1683 步） | 约 1 s 后静止（共 669 步） |

## 5. 风险

- 关节处的缝：块是刚体，大幅弯折时相邻块之间有缝 / 交叠。
- 起步就扎进表面的小刚体可以比起步深度再多下沉约 1 cm（测试里一只起步扎进 4 cm 的手到了 3.1 cm 中心深度），之后不再加深。
- 没有预热的角色（敌人、队友）在玩家死亡那一帧同步捕获：这次坐骑 92 ms + 建形状 44 ms；预热只覆盖坐骑。
- GPU 位移、着色器形变不在 CPU 网格里；离线 A/B 用了全部子网格（属性掩码全开），游戏里按当前显示的属性。

## 6. 协调者裁决（2026-11-29）

1. 范围：只给玩家自己的布娃娃。
2. 保存值为 Accurate 的配置：勾选显示为开，走新路径。
3. 全部单面。
4. 公告板这一批只用于网格块，Fast 保持逐位相同；Fast 的同一问题记为后续（PROJECT_LOG §5）。
5. A/B 的坐骑网格离线从游戏数据重建。

## 7. 已知限制与后续

- 单向耦合：坐骑的布娃娃感觉不到骑手的重量。
- 胶囊（关）仍然跟着动画、不跟着驱动它的布娃娃（§1.3，12–20 cm）——后续，见 PROJECT_LOG §5。
- 标准回放集里 32 份旧 Accurate 录制不再可回放；要么接受 65 份的标准集，要么开着新选项重录。
- 薄的单层面只从正面挡；敌人 / 队友的尸体仍用胶囊。
