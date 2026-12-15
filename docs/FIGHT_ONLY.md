# Fight Only（War Selector 页签 → Fight Only 卡片）

War Selector 页签里的 “Fight Only” 卡片：从任务战斗、单人任务副本、副本（含中间 Boss 房间）、讨伐和大型任务里选一场，直接开打（可传送到普通地图或事件地图）。本文件是这块的需求、数据来源和代码落点的唯一来源。

## 1. 界面

- 搜索框 + 两个下拉：左边是资料片（All chapters + 六个资料片，名字取 `ExVersion` 行），右边是种类：All battles / Main Scenario / Side Quests / Class & Job Quests / Role Quests / Dungeon / Trial / Raid。过滤只比较下标和行号，不比较文字（各语言客户端结果相同）。
- Dungeon / Trial / Raid 的英文字样是界面文字，也是已保存配置名 `"[CutScene] <Kind> - <Title>"` 的一部分，不翻译。
- 列表标题按客户端语言从表里读（`BattleNames`，按行号）：任务名、副本名（`ContentFinderCondition.Name`）、角色名（`BNpcName` / `ENpcResident`）。有中间房间的副本和大型任务（Alliance raid）的最终 Boss 条目显示 “<副本名> - Final Boss: <Boss>”，房间显示 “<副本名> - Boss N: <Boss>”。

## 2. 条目（`CombatSimulator/DutyBattle.cs`、`QuestBattleCatalog.cs`、`QuestBattleFlow.cs`）

- `DutyBattle.Type` 是该副本 `ContentFinderCondition.ContentType` 的行号（2 副本、4 讨伐、5 大型任务），由 `Tests/QuestBattle` 对照游戏数据检查；不再用 Instance 号段猜（2026-12-14 前是 `Instance < 20000`）。
- 副本、讨伐：一个开场一条，落点是竞技场的 `Level`（类型 51）标记，不在导航网格上时用 planmap 的 PopRange 坐标。
- 大型任务（2026-12-14 加入）：
  - 普通 8 人：每一层（Turn / 层 / Circle / M 号）是独立竞技场，各一条。
  - 联盟大型任务（Alliance）：最终 Boss 一条，前面的 Boss 作为房间（`DutyBattle.Intermediate`，Boss N = planmap 的 `LVD_boss<N>` 图层编号）。
  - 零式（Savage）与普通版同一套地形（`TerritoryType.Bg`）同一个 Boss，不单列；绝境战（Ultimate）客户端数据里没有 Boss 名，不收录。
  - Boss 来源：副本目标文本 “Defeat X / Slay X”（按 `BNpcName` 找行，名字有多个行号时取同一档内容中位数附近的那个）；没有目标文本时，`InstanceContent.BNpcBaseBoss`（Lumina 的字段名有误：对大型任务它是 `BNpcName` 行号）；七个联盟大型任务客户端两者都没有，Boss 名由人工给出、行号仍从 `BNpcName` 解析（代码注释标为 “named by hand”）。
  - 落点：竞技场 `Level`（类型 51）站得住就用它；否则把这个标记（或 `LVD_boss<N>` 标记）在 10 m 内、上下 6 m 内挪到 vnavmesh 缓存网格上（每张缓存网格都站得住、周围 36 个探测点至少 30 个是地面）。
- 副本中间 Boss：planmap 的 `LVD_boss<N>` 图层（有的副本没有这类图层，那些房间来自第二轮数据）；本轮新增的三个房间，Boss 取名字行号与最终 Boss 相邻、`BNpcBase.Rank` = 6 的角色。
- 第四轮（2026-12-14）：更宽的 planmap 图层分类（`mboss` / `middleboss` / `boss` 图层、竞技场围墙 `sgvf_w_lvd_b0118`、玩家 PopRange）找到的 Boss，逐个人工审过后加入：副本房间 Pharos Sirius - Boss 3: Tyrant、Brayflox's Longstop - Boss 3: hellbender、Hullbreaker Isle (Hard) - Boss 1: Sanguine Sirens（三个角色）；水晶塔 Syrcus Tower 的 Boss 1 原来站在 Xande 的竞技场里，改到 Scylla 的 `LVD_mboss_01`（键不变，只改位置），新增 Boss 2 Glasya Labolas、Boss 3 Amon；Aglaia - Boss 2: Rhalgr、the Copied Factory - Boss 3: Engels；新大型任务 Thaleia（最终 Boss Eulogia + 房间 Thaliak / Llymlaen / Oschon，人工给名字）、巴哈姆特 Binding Coil Turn 1（Caduceus）/ Turn 2（ADS）、Final Coil Turn 1（Imdugud）。代码是按审过的清单（`round4\emit.tsv`）由探针的 `emit` 模式打印出来的，每条注释写了来源图层；落点同样挪到 vnavmesh 缓存网格上。未收录（Euphrosyne 的 Halone 位置是猜的、Castrum Meridianum / Praetorium 没有 Boss 的竞技场、Mt. Gulg / the Twinning 没有导航网格缓存、Anamnesis Anyder 的 kyklops 不在网格上）见 `C:\PROJECT\cs-quest-research\round4\left_out.txt`。
- 生成脚本不进仓库，在 `C:\PROJECT\cs-quest-research\round3\`（`generator_Program.cs`、`left_out.txt` 是未收录清单和原因）。

## 3. 排序（`CombatSimulator/BattleOrder.cs`，全部从表计算，没有手写名单）

- 先按资料片分组（“Other” 在最后）。
- 剧情顺序（All battles 和四个任务种类）：
  - 主线任务按 `ScenarioTree.Unknown0`（剧情指引的顺序号）。
  - 其他任务排在它要求的最新一个主线任务之后（顺着 `PreviousQuest` 整条链），同一位置再按在自己链里的深度、等级、纪行（`CompleteJournal`）行号。整条链都不需要主线的，从链头等级所在的位置开始（同资料片里等级不超过它的最后一个主线任务之后）。所以一个任务永远排在它前置任务的战斗之后。
  - 副本 / 讨伐 / 大型任务排在解锁它的任务（`Quest.InstanceContentUnlock`）之后；没有解锁任务时按需求等级放。同一个任务解锁的几个副本保持任务搜索器顺序。
  - 一个副本的房间：Boss 1、Boss 2 …… 然后最终 Boss。
- 任务搜索器顺序（右下拉选 Dungeon / Trial / Raid 时）：`ContentFinderCondition.SortKey`，房间顺序同上。
- 守护：`Tests/QuestBattle`（`Ordering.cs`）检查样例顺序、各种类与 SortKey 一致、主线战斗与 `ScenarioTree` 一致、5600 多对“前置任务 → 后续任务”战斗的先后。

## 4. 传送与 Bail（Hyperborea）

代码：`Plugin.QuestMaps.cs`（等待与落地）、`Plugin.SceneTravel.cs`（Bail、重载后接管、卸载）、纯规则 `SceneTravelGuard.cs`（`Tests/SceneTravelGuard`）。

- 起因（dalamud.log 2026-12-14 20:44）：Bail 刚发出 Revert，插件 0.1 s 后被热重载；Hyperborea 的 `Revert` 不清 `SavedZoneState`，于是它保持开启、留着回程点。新实例不认得这次旅程，下一次 Fight Only 只写了 “waiting for Hyperborea”，然后一直等（旧的等待上限是 180 s），等待期间 Bail 被禁用、其他条目也被挡住，直到手动在 Hyperborea 窗口关掉它。
- 等待上限：发出载入之前的等待（Hyperborea、玩家控制、纪行事件），同一个原因持续 15 s 就停（原因变化重新计时，总计不超过 60 s）；日志 `QuestMap: wait timed out … reason … hyperborea=…`，Fight Only 卡片上用橙字写出原因并提示 Bail out，聊天栏同一句。载入之后的 30 s 上限不变。
- 新的开始从不排队：有等待中 / 载入中 / 旅程未结束 / Bail 进行中，或 Hyperborea 留着上一次的状态（开着但带回程点、开着但没有存位置、关着但留了位置），按钮变灰并在悬停里写原因，日志 `QuestMap: not starting …`。用户自己在旅馆里打开 Hyperborea（开着、存了位置、没有回程点）照常可用。
- Bail 任何状态都能按：等待中 → 取消（如果 Hyperborea 不是这次请求自己打开的、又开着，一并重置）；载入中 → 取消并按旅程返回；旅程中 → Revert 回旅馆再关；没有我们的旅程但 Hyperborea 开着 → 在它载入的地图里先 Revert 到它的回程点再关，已在回程点或没有回程点就直接关。日志 `QuestMap: Bail steps=… hyperborea=…`。同时打开的 “Quest Battle” 小窗里的 “Cancel battle” 走同一个 Bail。
- 加载时接管：插件加载后第一次有玩家时，若上一实例记录的旅程（AppDomain 里的弱引用，必须正是 Hyperborea 当前的 `SavedZoneState` 对象）还在：人在旅馆或上一实例卸载时正在 Bail → 继续把 Bail 做完（日志 `QuestMap: resuming Bail after reload`）；人还在那张地图 → 接管旅程，卡片提示用 Bail out 回去（`QuestMap: recovered Bail …`）。记录对不上但 Hyperborea 留着上一次的状态 → 卡片提示 Bail out 重置（`QuestMap: Hyperborea left on at load …`）。
- 卸载时：等待中且 Hyperborea 是这次请求打开的 → 关掉它；Bail 进行中 → 记一个标记让下一实例做完；载入中 / 旅程中 → 记录留给下一实例接管。只在游戏会话还在时动 Hyperborea（关游戏时不碰）。

## 5. 检查

`Tests/QuestBattle`：条目数、种类与 `ContentType` 一致、地图可解析、Boss 可生成且在名字目录里、日 / 德 / 法三种语言标题和角色名都从表里读到；装了 vnavmesh 时新加条目的落点逐个在缓存网格上检查（`Landing.cs`，没装则跳过）。

`Tests/SceneTravelGuard`：等待上限、重载后接管、Bail 在 1152 种状态组合下的行为、卸载时留下什么，以及 2026-12-14 那次卡住的过程重放。
