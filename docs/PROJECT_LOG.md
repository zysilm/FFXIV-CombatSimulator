# 项目记录：现行决定、教训、待验证与本轮工作区

本文件是项目的长期记忆，也是当前一轮工作的黑板（2026-11-14 建立，参照 vestra-player 的 `doc/process/rounds/history.md`）。流程规矩在 [AGENT_WORKFLOW.md](AGENT_WORKFLOW.md)。

## 1. 怎么用这个文件

- **改某个领域前先读 §2–§4**：现行决定不要推翻，死路不要再走，待验证的东西别当成已验证。
- **本轮工作区（§6）是黑板**：当前任务的简报、子代理报告要点、待用户裁决的问题都先记在那里。
- **一轮结束时折叠**：持久的决定写进 §2，教训写进 §3，没验证的写进 §4，搁置的写进 §5；然后清空 §6 的日志。细节留在 git 里（提交说明、旧版本的本文件），不在这里堆叙述。
- **一条一行**：日期 + 结论 + 出处（提交号或文档）。用户亲口定的标“（用户裁决）”。
- **子系统文档仍是唯一来源**：`docs/<FEATURE>.md` 写需求、设计和代码落点；本文件只放一行结论加链接，不复制内容。两边冲突时以子系统文档为准，并顺手修正本文件。
- 这是公开仓库：私有模块、实验性内容和用户个人信息不写进来，留在协调者的私有记忆里。

## 2. 现行决定

### 工作方式 / git

- 协调者 + 子代理工作流，实现交给后台子代理，主线留给讨论（2026-11-14，用户裁决）→ [AGENT_WORKFLOW.md](AGENT_WORKFLOW.md)。
- 只有协调者提交推送；不用 `git stash`、不强推、不改历史；提交只 `git add -A CombatSimulator Tests docs CombatSimulator.sln CLAUDE.md ':!CombatSimulator/Dev/Experimental'`。
- 对用户一律中文；界面指引写确切页签名和折叠栏标题，先在 `Gui/MainWindow.cs` 核对（2026-10-24，用户裁决）。
- 简短反馈既像报 bug 又像提需求时，先一句话复述确认再动手；修 bug 只改根因（2026-10-25）。
- 重写就删干净，旧路径不留作退路（2026-11-13，用户裁决）。
- 持久的决定和教训，在产生它的同一批工作里写进本文件（2026-11-14）。

### 重构 / 库

- 布娃娃及相关物理中与游戏无关的部分是独立公开库 **AdvancedRagdoll**（仓库 `zysilm/AdvancedRagdoll`，nuget.org），插件以 NuGet 包引用；库先只面向 .NET（2026-11-14，用户裁决）→ [REFACTOR_PLAN.md](REFACTOR_PLAN.md)、[RAGDOLL_LIBRARY_ARCHITECTURE.md](RAGDOLL_LIBRARY_ARCHITECTURE.md)。
- 重构期间行为必须完全一致，定义为同一份录制输入下前后输出逐位相同（2026-11-14，用户裁决）。守护：布娃娃回放 `Tests/RagdollReplay`（97 份：55 份公开版金标准 + 42 份 3 版录制，在 `%APPDATA%/XIVLauncher/pluginConfigs/CombatSimulator/ragdoll-rec/`，**不进仓库、不要删**）、`Tests/CombatReplay` 逐帧战斗金样、`Tests/PluginOrder` 构造/每帧/释放顺序。
- 设置可改为每帧开头读一次；网格体积不开确定性模式（2026-11-14，用户裁决）。
- 插件侧：敌我一种战斗单位与一个控制器基类（`CombatantController<TSelf>`）、一条伤害结算（`HitSettlement`）、规则部件（`BattleRules`/`IBattleRule`）、`Plugin.cs` 拆成 `Composition/` 模块（2026-11-14，`ff70c68`、`a30642b`、`c90980d`）→ [PLUGIN_ARCHITECTURE.md](PLUGIN_ARCHITECTURE.md)。
- 部件分离（肢解）的物理先不进公开库（2026-11-15，用户裁决）。

### 战斗数值

- 一套数值：玩家、队友、敌人同威力同伤害，技能按自己 MP 池同比例扣蓝；强度档位管血量，唯一例外是 Boss 档的**敌人**造成的伤害 ×2（2026-11-13，用户裁决，`47f0a69`；Boss ×2 为 2026-12-13 用户裁决）→ [COMBAT_BUDGET_MODEL.md](COMBAT_BUDGET_MODEL.md)。×2 只在 `DamageCalculator.Deal` 一处乘（常量 `CombatBudgetModel.BossDamageFactor = 2f`，按攻击者状态上的 `Tier` 判断），所以普攻、技能、多目标、远程/延后命中全部覆盖；技能、出手节奏、血量、招架/反击规则不变；Boss 档的队友（`IsCompanion`）和玩家不翻倍；无界面选项。所有生成路径（`NpcSpawner` 的 War Generator/配方/任务与副本阵容、`NpcSelector` 的地图敌人）都把档位写进状态。守护：`Tests/CombatBalance` 的配对测试。
- 伤害按每秒威力计，装备/属性不参与；等级只按与玩家的差距，用“等级价值”曲线放大且不封顶（2026-11-11，`848bf39`、`ef0e0e8`）。
- 强度下拉默认 Auto（读 `BNpcBase.Rank`）；HP 倍率选项已删（2026-11-11，`697f2bb`）。
- 配方里的敌人也用同一组强度和等级，不再各自一套（2026-11-11，`83621e9`）。
- 队友也付 MP；被复活的人 50% HP、0 MP 回来（2026-11-13，`6e38892`、`3ac6147`）。
- “Damage Multiplier”选项已删除（只作用于玩家自己的技能，用不上；旧配置里的值被清掉）（2026-11-15，用户裁决，`6ba4df6`）。用户的配置在 2026-10-25 之后不知何时变成了 5.0（滑条最大值，用户不记得动过），所以删除后玩家技能伤害从 5 倍回到 1 倍；用户选择保持 1 倍（一套数值）（2026-11-15，用户裁决）。暴击/直击开关仍只作用于玩家自己的技能。
- 动作战斗是唯一战斗方式，旧的 tab-target 模式和 `ActionMode` 开关已退役（2026-11-13，用户裁决，`94b7f18`）。
- Fighting Mode（实验性 1v1 横版：2D 车道、武器 hitbox、格斗 AI、KO 镜头）整体删除，不留退路；`ActionMode` 恒为 true；退役键见 `Configuration.cs` 的 `RetiredOptionNames`（2026-11-15，用户裁决：不再使用）。
- 敌人技能从武器推导真实职业技能（武器→`Item.ClassJobUse`→职业→GCD 伤害技能），不再有行为下拉；只取 Spell/Weaponskill，优先 recast ≤2.55 s 的 GCD（2026-07-20，`b53668e`）。
- 招架成功才响“叮”声：按下时静音，成功时重放招架时间线让游戏自己再发一次（2026-06-20，`25e8840`、`62cd4a9`）。
- 玩家的攻击在接触时刻整体结算（2026-12-13，用户裁决）：按键当帧只做“已承诺”的事（扣 MP、冷却、起手动画、选定目标并掷伤害）；扣血、伤害数字、受击反应、仇恨、伤害统计、普攻回蓝、击杀与死亡都等到接触时刻，和火花/顿帧/镜头抖动同一帧（火花改由结算触发，不再各自计时）。近战与法术的接触时刻 = `Configuration.HitFeedbackDelay`（0.38 s，唯一常量）；弓/枪（含舞者）物理攻击 = 敌方弓手同一条 `RangedContactDelay`（0.6 s + 距离/箭速），箭矢落点、火花、数字一致。走敌方已有的 `HitSettlement`/`DeferHit`（`HitSettlement.ProcessPlayerAction` → `SettlePlayerHit`），在途的一击是 `PlayerHit` 对象（技能、目标、伤害、结算时刻；落地前可改倍率 `DamageScale`、取消 `Cancelled`、加标签 `Label`）。规则：结算时逐目标复查，已死的目标不吃伤害、无数字无火花（AoE 逐个判）；玩家在接触前倒下或被俘，近战这一击作废（与敌人死后不出手一致），已射出的箭照样命中（与敌方箭矢一致）；击杀的那一击现在也有火花和镜头抖动（旧版因目标已死被跳过），但不对倒下的身体顿帧。守护：`Tests/CombatReplay` 的 `PlayerHitReplay.cs` 与 `golden/player-hits.txt`。
- 自己出招时可以招架，招架成功触发反击（2026-12-13，用户裁决）：删掉出招期间的招架锁（`GuardCancelLockRatio`/`guardLockoutTimer`），只有招架自己的计时（开启中/恢复/冷却）能拒绝按键；招架不打断出招，原来那一击照常在接触时刻结算。技能（不含普攻）从按键到动画时长结束期间招架成功 → 立刻对被招架的那个敌人追加一次同技能的伤害 ×N（无动画、不耗 MP、无冷却，不看距离；范围技能以该敌人为圆心，扇形/直线朝向它；每次技能最多一次，反击本身不再触发反击；目标当时已死则作废且不占用这次机会）。N 由招架圈收缩速度决定：速度 = 动画速率 / 该次出手的前摇秒数（每秒合拢次数），线性映射到 [1.5, 4.0]，端点取前摇可取的最慢/最快（第 60 帧 2.0 s → 1.5，第 9 帧 0.3 s → 4.0）；离线统计 8397 条怪物技能时间线里 6705 条有出手帧，中位第 20 帧（0.67 s → ×2.38）；人形敌人和远程/法术没有出手帧，用难度的固定前摇（Easy 0.6 s → ×2.53，Normal 0.39 s → ×3.32，Hard 0.3 s → ×4.0）。反击数字上方有斜体 “Counter”（与数字同宽、三分之一高、同色同描边同动画）。规则在 `Action/PlayerCounterRules.cs`（与游戏无关），测试 `Tests/PlayerCounter` 与 `PlayerHitReplay.cs` 的 counter 场景。无界面选项。
- 招架的恢复 = 招架动画剩余时间，周期内的按键缓冲一次（2026-12-13，用户裁决）：一个招架周期 = 招架动画时长，开头是生效窗口（各难度不变），之后恢复到动画结束；固定的 `GuardRecovery` 0.35 s 与 `GuardCooldown` 0.15 s 已删除。动画是 `battle/weapon_guard`（时间线 78，所有武器/职业同一条；`GuardTimelineId` 非 0 时读那一条），TMB 头里作者时长 25 帧 = **0.833 s**，读不到时回退 0.833 s。挥空后从按键起的锁定：Easy 0.65 → 0.83 s、Normal 0.57 → 0.83 s、Hard 0.50 → 0.83 s。连锁：每挡下一次重播动画，所以最后一次挡下后 0.83 s 才能再举（旧：连锁结束后 0.35 s）。周期内（生效中或恢复中）的按键记一格（最新一次），周期结束的那一帧自动举盾，是一次普通招架；按住不重复；死亡或战斗结束清掉。连按覆盖率 = 生效窗口/周期：Easy 36%、Normal 28%、Hard 20%（60 帧/秒实测；旧规则按算式为 46%/39%/30%）。日志每周期一行 `Guard: press buffered (…), opens in …s` 和 `Guard: buffered press opens the guard.`。规则在 `GuardTimers`，测试 `Tests/PlayerCounter`。
- 怪物普攻借用的动作行若是范围技，普攻就用那一行的真实范围（2026-12-13，用户裁决）：普攻从模型家族的攻击池（`NpcModelActionTimelineProvider`）随机借一条 Action 行的动画；借到的行是范围（圆/扇/直线/环，非单体）时，预兆和命中判定都用它的形状与尺寸，锚点/朝向与真实技能相同（同一条 `TelegraphShape.Build`）；单体行、无行的家族时间线（ActionId 0）、普通普攻仍是目标脚下 2.5 m 小圆。伤害、威力、节奏、招架/反击规则不变（仍是普攻；Boss ×2 照常）；范围内的队友照样被打，玩家招架只保护自己。**不加读条**，前摇仍是动画出手帧。关掉真实形状（`EnemyTelegraphRealShapes`）时仍是小圆。选择规则在 `Action/EnemyAttackArea.cs`（与游戏无关），尺寸上限：沿用怪物技能组的半径 ≤15 m、直线长 ≤20 m，另加直线宽 ≤15 m（只排除 m0934 的两条 40 m 宽横扫），超限的行仍借动画、预兆回到小圆。离线统计（游戏数据）：有字面时间线的 221 个家族里 175 个有攻击池，其中 154 个（88%）含范围行；池里 584 条中 410 条（70%）是范围，含范围的家族里普攻有中位 80% 的概率变成范围。形状：施法者圆 193（半径中位 6、p90 10、最大 15）、扇形 153（中位 6、最大 15；90° 86 条、120° 52、60° 14、270° 1）、直线 34（长中位 6、最大 20；宽中位 3）、目标圆 30（中位 5、最大 12）、环 0。CastType 3/4/5 另加施法者碰撞半径（大体型 Boss 上 15 m 扇形会到 20 m）。前摇：410 条中 306 条有出手帧，中位第 23 帧（0.77 s；扇形中位 0.83、施法者圆 0.67），最短 0.30 s；其余 104 条用难度前摇（Easy 0.6 / Normal 0.39 / Hard 0.3 s），所以 Normal/Hard 下 110/410 条前摇 < 0.4 s。闪避粗算（站在近战位、6 m/s、反应 0.25 s，计入招架宽限期）：Normal 下 144/410（35%）来不及跑出，75/410 即使零反应也跑不出——玩家主要靠招架，队友躲不开。守护：`Tests/MonsterSkills`。

### AI 移动 / 寻路

- DotRecast 自建导航网格 + DetourCrowd 是敌人和队友**唯一**的移动方式；不在网格上就原地站着并记日志（2026-11-13，用户选方案 1，`3a08643`）→ [AI_MOVEMENT_REWRITE.md](AI_MOVEMENT_REWRITE.md)。
- 距离一律用水平身体间隙；射程统一 `ReachNow`；进入射程就出手，不等走到站位（2026-11-13，`9a79624`、`6177609`）。
- 网格按连通块管理：玩家所在块可走，有人站上去的块自动打开，屋顶/栏杆顶无人站则关闭（2026-11-13，`2712d31`、`9afa6d0`）。
- 离网格 4 m 内的角色吸附到网格；写回高度取网格附近的真实地面，不取屋顶（2026-11-13，`551e4f4`）。
- 战术（逃跑、近战排队、绕圈）只给目标点和速度系数，交给人群；队友 10 m 拴绳只在守尸时生效（2026-11-13，`3a08643`、`6177609`）。
- vnavmesh 只剩：全图放怪选点、观众、镜头；地图散开在没有 vnavmesh 时不显示，不做降级（2026-11-13，用户裁决）。
- 敌方近战同时打一个目标的人数有上限（Combat 页签 → Enhanced enemy tactics → “Melee attackers at once”，3–20，默认 8）；超出的在外圈等位。只管敌人，不管队友（2026-11-02，`0797f50`、`74dce5a`；2026-11-13 改为把等位点交给人群）。

### 仇恨 / 选目标

- 敌我双方用同一套权重按概率抽目标（威胁、拥挤、距离、低血、是否在打它、局势），保持 4–8 s 再抽；取代固定打分（2026-11-13，用户裁决“仇恨采用概率式”，`3891b98`）。离线 `Tests/TargetingSim` 100 种子：野战胜率 98%（旧 100%）、用时 84 s（旧 79 s）；守尸胜率 45%（旧 39%）；每分钟换目标 3.7 次（旧 20.9）。
- 跪地复活/祈祷的人：对敌人是破绽 ×3，对队友是要掩护的人 ×3；抢尸者对持尸者 ×100，守卫对抢尸者 ×30（2026-11-13，`3891b98`）。
- 待戮者只有在附近没别的目标时才会被处刑（2026-11-13）→ [WAR_GENERATOR.md](WAR_GENERATOR.md) §2.2。

### 战争生成器与战斗规则

- Virtual Enemies 页签扩为 War Generator：任意生物可当队友、地图散开小队、巡逻、battle profile（JSON）全面接管（2026-11-13，用户裁决，`0e35d95`）→ [WAR_GENERATOR.md](WAR_GENERATOR.md)；规则以该文档 §2 为准，不要重新设计。
- 复活规则三选一：Stay down / Spring and Autumn / Warring States（2026-11-13，用户裁决，`1dd6e23`、`7e27feb`）。
- 人质只属于战国，只在选了战国时出现（2026-11-13，用户裁决，`fe66afc`）。
- 春秋：同时只有四分之一的队友去救人，先救主公再救坦克；不派人进敌多我少的地方；复活被打断时进度回落而不清零（2026-11-13，`c763b23`）。
- 战国夺尸：尸体取布娃娃骨盆；按人数判定（3.5 m 内守卫不少于抢尸者就抢不走）；共用进度条，被挤开半速回落；布娃娃未启动前进度最多 95%；grab 失败每 0.4 s 重试、最多 8 s（2026-11-13，`4c4535f`、`244246f`、`71fe043`）。
- 不做程序化姿势：待戮、祈祷都用游戏现成 emote；纯客户端表现，不发包（2026-11-13，用户裁决）。
- profile 带自己的战斗规则（规则、人质、抢尸）；Imperial Decisive Battle（玩家 + 8 名石之心 90 级 Normal 对 100 级 Strong）和 Defense of the Imperial Palace（20 对 20 Baron knight，100 级 Normal）是战国、不开人质、开抢尸，其余 profile 是春秋、不开人质；profile 不再关闭 NPC 碰撞（2026-11-13，用户裁决，`66d23b7`）。

### 界面 / 显示

- 界面极简：调试和内部参数不进界面（斜杠命令可以），选择用下拉，不让用户手填编号或文本（2026-10-24，用户裁决）。
- Professional Mode 精简：删掉的控件改为常量，常量取用户已保存的值；用户改过的偏好保留为控件（2026-11-09，用户裁决，`6da2a1e`…`0a7b2fe`）。
- 精简时的取舍：Enemy Control 的攻击功能删除；Guided Collapse 只留膝盖跪下（2026-11-22 起是 “Death guidance” 下拉里的 Knee buckle 一档，折叠栏已删，见下面“死亡引导”）；逐骨表和 Bone Profiles 删除；近战同时攻击上限滑条保留（2026-11-09，用户裁决）。
- Glamourer 的死亡/重置套装功能已删；Targets、Party 并入 Combat 页签；Armor Detachment 移到 Ragdoll 页签（2026-11-11，`cbe891d`）。
- Armor Detachment 的 “Still-attached pieces follow the body” 已删除，连同它为 true 时才走的路径（尸体被投到抓取/托举上时，还穿在身上的衣物跟着搬走：`DismembermentController.ShouldCarryExternalRig`、`IsGarmentWorn`，以及交给库的 `CarryExternalRigOnAnchor` 回调——库里回调为 null 即“什么都不带”，与原来选项关时一样）；用户保存的值是 false，行为不变；退役键 `KoStripGarmentFollowsBody`（2026-11-21，用户裁决）。
- 伤害数字由插件自己画（客户端角色不显示游戏的 flytext）；别人的数字不弱化，只强化玩家自己的：打出去橙金粗描边不飘动，挨打红色带负号、在胸口高度（2026-11-13，用户裁决，`a371a6e`、`66d23b7`）。
- 名字和数字默认只在玩家自己的血条上；其他人是小血条，只在“有关”时显示（队友 10 m 内，用户确认合适）；敌人按视线显示，看不到敌人时脚下罗盘指向最近的敌人；匿名模式优先级最高，隐藏全部名字和数字（2026-11-13，用户裁决，`e0553d5`、`00f9d20`、`8a8d4ea`）。
- 血条前缀是固定状态词，由状态自动决定；自定义 Sim Label / Dead Label 输入框已删（2026-11-13，用户裁决，`7e27feb`）。
- 结果 banner 一直显示到重置，下面一行写原因，称呼用 you / your；标题：DISGRACED（尸体被抢）、ROUTED（被俘者被处决）、ANNIHILATED（全灭）、REMAINS SECURED（战国主公阵亡但尸体守住）、VICTORY；新模式由规则部件实现 `DescribeOutcome`（问全部部件，后答覆盖先答；B6 起）；Settings → GUI Settings → Show Battle Result Banner 可关（2026-11-13，用户裁决，`8a8d4ea`、`66d23b7`）。
- 结果 banner 的标题和原因行可由用户改：每种结局一个稳定键（`Battle/Rules/OutcomeTexts.cs`：Victory.PlayerAlive / Victory.PlayerFell / Defeat.Annihilated / Defeat.Executed / WarringStates.LordFellCaptivesExecuted / WarringStates.RemainsSecured / WarringStates.CorpseSeized），规则只挑键、给默认词；设置 `ResultBannerTexts` 只存改过的字段（空或等于默认即不存，默认词以后改了未动的结局照样跟着变）；界面 Settings → GUI Settings → Show Battle Result Banner 下的 “Banner texts” 折叠项：下拉选结局 + Title / Reason line 两个输入框 + Reset / Reset all。这是“只用下拉、不让手填”的获批例外（2026-11-27，用户要求）。
- 状态词：Killed in battle / Executed / Corpse captured，不用 Fallen（2026-11-13，用户裁决，`8a8d4ea`）。
- 开发者隐藏功能 HP drain：Combat 页签 → Simulation Controls → “HP drain (Dev)” + “% max HP per second” 滑条（0.1–10，默认 1），只在开发者功能解锁时显示（公开版不出现、不生效）；模拟进行中每帧平滑扣**模拟** HP（`CombatEngine.DrainPlayerHp`，不走 `OnDamageLanded`，无伤害数字/受击），到 0 走正常 `OnEntityDeath`；被俘、已死、未开始时不扣；设置 `DevHpDrainEnabled`（默认关）/`DevHpDrainPercentPerSecond`（2026-11-22，用户要求）。
- Ragdoll 页签 → Ragdoll Trigger → “Activation Delay (s)” 滑条旁加 “-”/“+” 按钮，每次 ±0.1 s，夹在滑条范围内、取整到 0.1、立即保存（2026-11-22，用户要求）。

- 敌人范围只画插件自己的轮廓，游戏原生 omen 已删（2026-12-13，用户裁决：“位置不对，修不好就删”）：Combat 页签 → Map Enemies 折叠栏 → Enemy skills → Area markers 只剩 Drawn outlines / Classic circles；`EnemyOmenVfx`、设置 `EnemyNativeOmenVfx` / `EnemyAreaOverlayWithOmen`（进退役键表）、“Outline over omen” 勾选、`ActionData.OmenVfxPath` 一并删除；已保存的 Game omens 读成 Drawn outlines（真实形状开关不变）。Omen 表仍只用来读扇形角度。原因见 §3 游戏数据 / 逆向 2026-12-13 条。

### 默认值 / 配置

- 改默认值只影响新装和重置；动用户已保存的设置要先问（2026-11-14）。
- 退役的设置写进 `Configuration.cs` 的退役键列表，旧配置读入时清掉；删字段要连同 `[JsonExtensionData]` 里的旧键一起清（2026-11-09）。
- 2026-11-13 新默认值：布娃娃开、身体停下即启动（固定延迟档仍是 1 s）；Mesh LOD 开 5.5 mm；战败嘲讽开、每 3 s（用户裁决，`66d23b7`）。
- `RagdollAnatomicalHingeAxis` / `RagdollAnatomicalRom` / `RagdollAnthropometricMass` 默认关（2026-07-04，用户实测裁决，`8bdab5f`）。
- 精确地面（Ragdoll 页签 → Ground Detection → “Exact ground collision”，`RagdollExactGroundCollision`）和武器撞身体网格（Ragdoll 页签 → Weapon Drop → “Weapon collision” = Body mesh，`WeaponBodyMeshContacts`）默认关（武器为 Simple），原因是开销；只影响新装和重置，用户已保存的值不动、不做迁移（2026-11-29，用户裁决）。NPC 碰撞形状的 mesh 默认迁移（`MigrateNpcCollisionMeshDefault`）只记标志、不改值，默认骨骼胶囊不再靠两条迁移的先后顺序。

### 物理 / 布娃娃

- 物理问题用通用机制解决，不按部位/情况加特例规则（2026-11-11，用户裁决）。
- 躯干和大腿用按真实网格拟合的凸包；凸包顶点不落在极点，每个方向留有宽度的平面（2026-11-11，用户认可，`7ea8b86`）→ [RAGDOLL_FITTED_HULLS.md](RAGDOLL_FITTED_HULLS.md)。
- 布娃娃启动时机可选，含“身体停下即启动”（2026-11-11，`55f3145`）。
- 真实碰撞网格地面只给玩家自己的布娃娃，敌人和队友用采样网格（每块 2–17 ms）；地面块按身体伸展范围定大小（2026-11-11，`e975f7b`、`c40a27d`）→ [WATER_AND_EXACT_GROUND.md](WATER_AND_EXACT_GROUND.md)。
- 水面浮力：Off / Water（默认）/ Dense liquid（2026-11-10，`8f384ce`、`1a1bfbe`）。
- 他人尸体默认轻量物理（4 子步、掉落武器撞简单形状）；“Fine physics for everyone” 恢复全精度（2026-11-13，`3a424ea`）。
- 尸体只追踪够得着它的活人碰撞；只有可能碰到尸体的碰撞体才唤醒它；慢帧不追赶（2026-11-13，`261450a`、`82e5542`）。
- 每个停放的碰撞体有自己的停放点（相距 8 m）（2026-11-13，`c74bfc7`）。
- 运动学刚体移动速度超过 60 m/s 视为瞬移：设姿态、速度清零（2026-07-11）。
- 武器在角色死亡瞬间脱手，不等布娃娃延迟（2026-11-10，`26cbe19`）。
- 扭转治理器在子骨局部系做 swing-twist 分解，每步把超限扭转投影回上限（2026-07-04，`ef0d2d2`、`832d281`）。
- BEPU `FallbackBatchThreshold = 128`；对称 ROM 合并为一条锥约束（2026-07-03，`50473cf`）。
- 读最终骨骼姿态的效果一律挂 `BoneTransformService.OnPosePrepared`，不挂 `OnRenderFrame`（2026-11-01）。
- 尸体跟随（防剔除）只写本地玩家的 `DrawObject.Position`，从不写 `GameObject.Position`；写入放在 framework tick，不在渲染钩子里（2026-07-14）。
- 登出清理：`ObjectTable.LocalPlayer == null` 时不碰任何游戏内存（2026-07-14，`e9dbeaf`）。
- 头发物理（尤其开碰撞时会抖）不要求重构前后 1:1：55 份金标准录制时没开头发碰撞，无从对照；重构阶段不改头发的游戏行为，回放工具里头发输出可排除在逐位要求之外；头发以后可按协调者的理解重做（2026-11-14，用户裁决）。
- NuGet 发布用 Trusted Publishing（GitHub Actions OIDC，`NuGet/login@v1` 换 1 小时临时密钥），不用长期 API 密钥：nuget.org 策略 owner `zysilm`、repo `AdvancedRagdoll`、workflow `publish.yml`、environment `release`、glob `AdvancedRagdoll`；GitHub secret `NUGET_USER` = nuget.org 用户名（2026-11-14，用户指出 API 密钥已不推荐）。
- AdvancedRagdoll 库用 MPL-2.0，与插件相同（2026-11-14，用户裁决；先定 GPL v3，得知动态链接也受约束后改回）；闭源项目可以引用，改了库文件须公开该文件；Bepu 为 Apache-2.0，兼容。
- 私有模块：A3b/A4 需要时由协调者改接法，代码不进公开库（2026-11-14，用户授权协调者自行决定）。
- 插件以 NuGet 包引用 AdvancedRagdoll（`PackageReference`，精确版本，锁文件锁定），不用子模块，也不留源码副本；库很少改动，改动在库自己的仓库（`C:\PROJECT\AdvancedRagdoll`）里做，打 `v<版本>` 标签发布，插件再升 `PackageReference`（2026-11-14，用户裁决；流程见 `AGENT_WORKFLOW.md` §3）。库自己的离线测试搬进库仓库 `tests/`。
- 网格体积（两条工作线程）不开 BEPU 确定性模式：游戏行为不变，这条路径的录制只核对产物被正确回答，不要求逐位相同（2026-11-14，用户按协调者建议裁决）。
- 肘铰链轴取自骨骼局部参考姿势帧（与膝相同），不再用角色朝向（铰链轴一项已被下面 2026-12-06 的“弯曲平面法线”取代）；锁骨 0.7 kg（从胸扣）。躺姿/下落起始时手臂被甩开的根因（2026-12-05，`0e2340a`）。更正（2026-12-05）：`0e2340a` 同时把肘锁死了（折叠方向存在前臂骨局部系，随屈肘一起转，超伸墙永远离交接姿态约 18°），当时报的“手臂末态偏离 97°→63°”是肘被锁住的结果，不是手臂更稳；头几步的甩动确实降了（23.3/19.3/17.0 → 10.0/8.3/7.4 rad/s），修肘后保持不变。肘的折叠方向改为 `Cross(铰链轴, 上臂段)`（跟上臂走）并用 ContainStart 包住交接姿态，在库 0.1.0-beta.8 → [RAGDOLL_JOINT_MODEL.md](RAGDOLL_JOINT_MODEL.md) §2、§3。关节摩擦按所承载子树质量计算（B2）试过，8 秒内静止数退步，已放弃。
- 解剖 ROM 的参考系改为父骨骼相对参考姿势的朝向（不再用 yaw/世界上方向），库 0.1.0-beta.8（未发布，分支 `feat/anatomical-rom-d`）；ROM 默认仍关，待游戏内验证 → [RAGDOLL_JOINT_MODEL.md](RAGDOLL_JOINT_MODEL.md)（2026-12-05）。踝不能固定到小腿参考姿势（站姿膝侧弯恶化）。
- 肘没有“被动伸直伺服”，膝保留（用户裁决，2026-12-06）。`AddAnatomicalHingeRestBias`（目标 0、10 Hz、力矩上限 200）只对膝生效（库 `HasPassiveHingeRest`）；肘的角度只由限位墙、重力、接触和关节摩擦决定。不做抓取特例。库 0.1.0-beta.8 本地包（未发布，分支 `feat/anatomical-rom-d`）→ [RAGDOLL_JOINT_MODEL.md](RAGDOLL_JOINT_MODEL.md) §2、§3。
- 肘关节铰链轴取交接姿势的弯曲平面法线 Cross(上臂, 前臂)（AdvancedRagdoll 0.1.0-beta.8）。弯曲小于 6° 用参考轴，
  15° 以上用弯曲平面，中间绕前臂轴平滑过渡。折叠方向一律为 Cross(轴, 上臂)。伸直墙保留 ContainStart，只为接近
  伸直且被动画摆成轻微反弓的肘。不再把前臂骨自身坐标系里的轴当作主路径。

### 镜头

- `CameraModeCoordinator` 是唯一的镜头写入方，按优先级仲裁（2026-07-03）。
- Camera 页新增 “Switch to Directed when a battle starts”，默认关；Camera 页控件占页面宽度 60%（2026-11-13，用户裁决，`3a90949`）。

### 自动死亡镜头（2026-11-22，用户裁决；当天晚些时候更正）

- **死亡过渡只留 Default，新增 Follow；Focused / Focused (self) / Delayed 删除（用户，2026-12-06，分支 `feat/duel-camera-distance`）**：Focused 系为把整个倒下的身体框进画面而后退，用户在游戏里看到的是“镜头太远”，df8703b 的收紧后退看不出差别；Delayed 把倒下交给决斗镜头。用户要的是“倒下时镜头别落后”。Follow：取景、距离、档案与 Default 相同，求解器把镜头主体的中心用 0.08 s 的临界阻尼弹簧平滑，这一帧走了多少就把注视点（连同绕它的眼位轨道）先带过去多少，眼位上限加上带走的长度、爬地仍 3 m/s；身体静止 / 被抓 / 换档案时不带，静止后与 Default 相同。存的数字 Default 0、Follow 4；旧的 1 / 2 / 3 不改写、读时当 Default（`DeathShotTransitions.Of`）。三者的代码（`FallEnvelope`、`DeathRestGate`、`IDeathShotTransition`、`TransitionLetsBegin`、决斗镜头的 `DeathShotHoldsOff`、`retreat` 测试等）同批删除。Default 逐位不变（13968 次运行），Duel digest 不变。离线：录像注视点平均落后 0.155–0.242 → 0.044–0.073 m（时间落后约 0.5 → 0.08 s），头 / 髋在画面里不降，静止后 0 次与 Default 差 > 5 cm；代价是眼位最快约 12 m/s（Default 约 6）、远机位一条录像 1 次眼位被放到地形上 → [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.2。
- **死亡镜头：被抓机位改回原距离、只调竖直位置；新增五个档案（用户，2026-11-22 夜）**：被抓机位的距离和镜头恢复到 `b2f76d7` 之前（胸到头，0.95 m 画面高 → 静止挂着约 1.5 m），只把画面下移到头顶在画面高 91%（`ShotAnchor.HeadTop`），“从头顶到大腿中部贴合距离”作废。新增 Level close / High close / High full body / Ground line close / Ground line full body（存的数字 15–19）；Ground line 两个按身体最低的投影点把身体放在画面底边（`ShotAnchor.Lowest`），不推近；五个都不受 Allow below ground 影响；原三个档案逐位不变 → [DEATH_SHOTS.md](DEATH_SHOTS.md) §4、§6.1。
- **记住上一次死亡的水平角度（用户，2026-11-22 夜）**：死亡镜头结束时把“镜头方位 − 死亡时角色的朝向”存进配置（`DuelDeathShotAngle`，一个值，跨会话）；下一次死亡从相机当前方位沿较短的弧平滑转到“朝向 + 记住的角度”（1.2 s 起，峰值 ≤ 150°/s），与高度 / 距离的缓动同时。**在重置时记录**：`Stop` 的最开头先存，早于释放相机；存的路径：重置 / 重开一场、停止模拟、复活、换相机模式、私有场景接管、卸载；换图、登出、出错、读不到身体时不存。只在玩家这次确实转过相机（或用的就是记住的角度）时存；被抓期间转的不计入。转的过程中玩家拖动 → 取消剩下的转动、只跟手。没有记住的角度 → 与之前逐位相同。Duel Camera 折叠栏有一个只在有值时出现的 **Forget angle** 按钮 → [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.1。
- **水平方向归玩家（用户，2026-11-22 夜，游戏内试过侧向偏好之后）**：Duel 死亡镜头不再选边。方位 = 倒下那一刻相机的方位 + 玩家的左右拖动（游戏相机自己的 yaw 的逐帧变化，一比一、不加弹簧不限速）；开始、静止、姿态变化、被抓、被挡时程序都不改方位。程序只管注视点（档案的主体）、仰角、距离，全部缓动；上下拖动仍锁定，滚轮改远近。视线被墙挡住时不换侧，沿原方向收近并放宽视角，挡的东西没了再缓回去。**选边的整套机制（候选侧、滞后、偏好、静止时重选、被挡换边、回退）和 “Side preference” 下拉同批删除**（设置 `DuelDeathShotSide` 退役）。档案只剩三个，按主体 / 距离 / 高度区分：**Low close**（原 Low three-quarter，数值不变，存的数字仍是 1）、Low on the face、Low full body；只在方向上不同的 Hips up to the face / Low from the feet / Low from behind 删除；**Auto 删除**（它只在方向不同的档案之间挑，方向归玩家后无事可做），默认 Low close。旧值迁移：Hips up to the face → Low on the face，其余 → Low close。被抓机位的主体改为**头顶到大腿中部**（注视点在两端中间，约下胸 / 腹部；距离按这段范围贴合，头顶上方只留正常的头部空间），被抓时方位同样归玩家 → [DEATH_SHOTS.md](DEATH_SHOTS.md) §4、§5、§6.1。下面几条里凡是讲选边、换边、侧向偏好、Auto、六个档案的，以这一条为准。
- **更正（用户，2026-11-22）：自动死亡镜头只在 Duel 相机模式下起作用；Directed 相机的死亡构图原样恢复**（以 `4ac3039` 为准：`TickDeath` / `SolveDeathFraming` / 凶手双人构图 / 锁俯仰钉缩放 / `OverrideDeathLookAt` / `HoldForCutscene` / 调试叠层 / “Dynamic Cam” 工具条 / “Death shot” 三选一 + Body coverage；六个 `DynCamDeath*` / `ShowDynamicCamToolbar` / `DynCamDebugOverlay` 设置不再退役；私有模块的入口回到原来的含义）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §9.5。下面几条里凡是说“取代 Directed 死亡构图 / 在 Directed Camera 折叠栏里”的，以这一条为准。
- 档案改为一族低机位镜头（用户游戏内反馈：只有 Low three-quarter 可用）：Low three-quarter（不变）、Low on the face、Hips up to the face、Low from the feet、Low from behind、Low full body + Auto；Face / Along the body / Overhead / Ground profile 删除。**换边永远缓动、没有硬切**；当前的边不坏就不动，要换取离相机最近的一侧。身体被抓起（Enemy Control 的抓取）时用 “When grabbed” 的两个机位（Level / Slightly above）。控件只在 Camera 页签 → Duel Camera 折叠栏：Duel death shot、When grabbed、Allow below ground（设置 `DuelDeathShot` / `DuelDeathShotGrabbed` / `DuelDeathShotBelowGround`；旧键 `DeathShotProfile` / `DeathShotBelowGround` 迁移后退役，已删除的档案 → Auto）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §4、§5、§6.1、§9.4。

- 自动死亡镜头取代 Directed 相机的死亡构图：5 个档案（Low three-quarter、Face、Along the body、Overhead、Ground profile）+ Auto，只用骨骼位置逐帧求解；第一版只拍尸体（凶手双人构图随旧构图删除，以后可作为档案回来）；“Death shot” 下拉改为档案下拉，Body coverage 滑条去掉，“Looking up” 以 Ground profile 保留；死亡镜头期间玩家只保留左右环绕和滚轮，俯仰锁定；默认一条连续镜头，无滚转 → [DEATH_SHOTS.md](DEATH_SHOTS.md)。P0/P1（轨迹导出 + 纯计算求解器 `Camera/DeathShots/` + `Tests/DeathShots`）离线门槛全过；P2（2026-11-22）已接进游戏：`Camera/DeathShotDirector.cs`，由 `DynamicCameraController` 驱动，旧死亡构图（`TickDeath`/`SolveDeathFraming`/锁俯仰钉缩放/`OverrideDeathLookAt`/`HoldForCutscene`/凶手双人构图/调试叠层/浮动工具条）同批删除，待游戏内验证。
- 眼位阻尼作用在绕注视点的轨道坐标上（直角坐标的缓动会穿过身体，也封不住视线转速）；换边只在开始、第一次静止、被移动后再静止、被挡 1.5 s、改档案时发生，每次死亡在身体被移动前最多一次 → [DEATH_SHOTS.md](DEATH_SHOTS.md) §5、§7。
- 运行时的约定（[DEATH_SHOTS.md](DEATH_SHOTS.md) §9）：位姿交接（`ActiveCameraController.PoseOverride`）是两级的，自动死亡镜头先写、过场镜头（owner 60）后写并覆盖；过场镜头占着相机时自动死亡镜头等待，交还后从过场留下的画面重新开始。玩家的左右环绕取游戏相机 `DirH` 的逐帧变化量、滚轮取 ImGui 原始滚轮（景别），俯仰锁定，重新选边时归零；游戏自己的缩放距离在镜头期间保持不变。设置 `DeathShotProfile` 默认 Auto，不从旧选项迁移（用户裁决）；`DynCamDeathFraming`（Directs 里的 Death）保留；退役键 `DynCamDeathIgnoreKiller`、`DynCamDeathBodyVisibility`、`DynCamDeathBodyBand`、`DynCamDeathAngle`、`ShowDynamicCamToolbar`、`DynCamDebugOverlay`。
- 地面查询不按网格缓存：求解器在阻尼之后才把眼位压到地面以上，网格化的地面高度在坡上会让眼位一格一格跳；只对同一帧内完全相同的查询去重，每帧射线数写在 `DeathShot:` 的 5 s 汇总里。
- （已撤销，见本节第一条）侧向偏好（2026-11-22，用户要求）：Duel Camera 折叠栏 **Side preference**（Nearest 默认 / Face side / Behind the head / Body's left / Body's right，设置 `DuelDeathShotSide`）。脸的朝向取自头骨相对绑定姿态的世界旋转（不假定骨轴；物理开始后读布娃娃写回骨架的姿态），只在选边的时刻用，换边照常缓动；脸朝天 → Nearest，脸朝地 → 头转向的一侧，偏好一侧被挡 → 另一侧并记日志。离线：静止时脸在相机一侧 Low three-quarter 76.5% → 87.7%、Auto 58.6% → 91.5%；Nearest 逐位相同 → [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.1。
- 私有模块：自动死亡镜头没有私有模块入口（私有场景占用相机时它不跑）；`ProfileFramingOverride` / `TemporaryDeathInputs` / `TemporaryDeathActor` 作用在 Directed 自己的死亡构图上，含义与 `4ac3039` 相同（2026-11-22 更正后）。
- Enemy Control 的 WASD / 左摇杆方向按**实际渲染的视线**的水平分量（`GameCameraView.Forward`），不按游戏相机的 `DirH`：死亡镜头或过场镜头接管画面时 `DirH` 与画面无关，按它算 W 会朝镜头走；水平分量退化（正俯 / 正仰）时才退回 `DirH`（2026-11-22）。
- 自动死亡镜头期间游戏自己的缩放距离和俯仰都保持在开始时的值；复活的 0.3 s 过渡里 FoV 跟着位姿一起插值；过场死亡镜头交还的同一帧自动镜头就接手 FoV（`CutsceneShotDirector.HandingBack`）（2026-11-22）。
- “Allow below ground”（2026-11-22，用户裁决：到地面以下做成选项，默认关）：Camera 页签 → Duel Camera → **Allow below ground**，设置 `DuelDeathShotBelowGround`。开启后低机位档案（仰角 < 0 的侧向）在躺地的尸体上保持配方的仰拍位置，眼位在地下（离线：仰 22°、1.25 m、深度中位 0.42 m，对应旧镜头的 19–26°、1.0–1.35 m、0.27–0.48 m）；地面不算遮挡，墙照算（按挡面的法线和高度区分）；其余档案和选项关着时的输出不变（逐位相同）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §9.6。
- 旧 Death Cam 仅存的三个镜头有 76–81% 的帧眼位离地不足 5 cm、多数在地面以下（当时关着相机碰撞，尸体躺地后等于从地下仰拍）；新镜头不进地面，同样的侧向在躺地后是贴地平拍（离线复现，`Tests/DeathShots`）。

### 决斗镜头（2026-11-22，用户裁决）

- 新增第三个相机模式 **Duel**（Camera 页签 → Camera mode：Game / Follow bone / Directed / Duel），不改现有两个模式；任何时候可用，为 1v1 调校：玩家与一个对手的双人构图，眼位在玩家背后偏一侧（近 36°、远 20°），近则紧、远则宽，关键时刻短暂推近（用户裁决方案草图，细节由实现定）→ [DUEL_CAMERA.md](DUEL_CAMERA.md)。界面只有一个 **Framing** 下拉（Tight / Standard / Wide）。
- 所有者 `CameraOwner.Duel = 16`：紧挨 Directed 战斗构图（15）之上，让 Enemy Control 附身（20）、自动死亡镜头（25）、私有场景（45）、Follow bone（50）、过场镜头（60）。位姿交接（`ActiveCameraController.PoseOverride`）现在是**三级**的：决斗镜头先写，自动死亡镜头覆盖，过场镜头再覆盖。玩家倒下的那一帧决斗镜头停下，死亡镜头从当时的画面接手；Duel 模式下死亡镜头总是开着（档案取 Directed 页保存的值），`DynamicCameraController` 在 Duel 模式、玩家活着时什么都不做。
- 镜头自己不越过两人的连线：交叉换位 / 换对手时重新选边（取离眼位近的一侧，走短路转过去）；只有玩家拖过去、或一侧被挡（先同侧让位 20–60°，不行才换侧）才越线，且从玩家背后绕。没有硬切（传送除外）。
- **游戏按自己相机的 `DirH` 移动玩家**，位姿交接后画面与 `DirH` 无关，所以决斗镜头每帧经协调者写 `DirH`，并从读回值减去写入值得到玩家的拖动。写的是“渲染 yaw 向‘玩家在连线上的正背后’靠拢，最多 30°”，不是纯渲染 yaw：离线闭环里纯渲染 yaw 下按住 D 是螺旋，向内一侧 1.3 s 收到 1.1–1.7 m、镜头被迫 222°/s 绕转；靠拢后 W 正对对手、A / D 是 2.8–3.4 m 的正圆（[DUEL_CAMERA.md](DUEL_CAMERA.md) §7.3、§8.2）。代价是屏幕正上方与 W 差约 20°；待游戏内判断，`DuelCameraSolver.MoveLean = 0` 即改回。
- 游戏自己也会转 `DirH`（Standard 移动方式下键盘 A / D 转身带着相机、Legacy 下跑动时相机回正、手柄自动回正）：只有鼠标键按着或右摇杆离开中心时才把 `DirH` / `DirV` 的变化算作玩家拖动，其余写回。Standard 下 A / D 因此是原地转身、绕圈用 Q / E；Legacy 下 W 朝对手、A / D 绕圈（按游戏的已知行为推的，待游戏内核对）→ [DUEL_CAMERA.md](DUEL_CAMERA.md) §7.2、§7.3。
- 没有对手满 2 s，决斗镜头把相机还给游戏（0.3 s 过渡）并等待，有对手再缓入（单人构图锁着俯仰和缩放，像相机被锁）。Duel 模式下相机碰撞补丁与 Directed 一样常开；Death shot 档案和 Allow below ground 在 Duel Camera 折叠栏里也能改。
- 死亡镜头和决斗镜头共用 `Camera/CameraCollisionWorld.cs`（从 `DeathShotDirector` 原样搬出的世界查询）。
- 关键时刻只用插件已有的事件：`CombatEvents.DamageLanded`（重击、击倒）和轮询 `TelegraphSystem.Active`（格挡成功、大招将至）；插件里没有“破防 / 硬直”事件，没有为镜头加玩法。
- “Switch to Directed when a battle starts” 不把 Duel 模式改成 Directed。

### 特效 / 语音

- Effects → VFX → “Others' skill effects”：All / Limited（默认，镜头 20 m 内、每秒最多 4 个）/ None；玩家自己的和打到玩家的总是显示。技能特效是插件自己生成的，游戏的战斗特效设置管不到，所以在插件里限（2026-11-14，用户提出问题，档位由协调者定，`def39cd`）。
- 弓/枪普攻在箭到达时结算（0.6 s + 飞行时间）；箭用弓模型自带的 `atr_arrow` 子网格（2026-11-01，`c8b60e1`、`aa35fbf`）。
- 台词分类只按日文意思判断，英文不管（2026-10-25，用户裁决）。
- 一个敌人只有一个声音，不跨声线借台词；缺台词就静默（2026-10-25，用户裁决，`2c831de`）。
- 寒冷地区的呼气白雾在模拟死亡的身体上停掉（2026-11-22）：钩住游戏生成白雾的 VfxContainer 每帧函数（`Effects/ColdBreathSuppressor.cs`，签名扫描，模块偏移约 `0x8CF2E0`），主人在模拟里已死（战斗进行中，且玩家 `PlayerState`、`NpcSelector.SelectedNpcs` 里的敌人、`Companions` 里的队友 `State.IsAlive` 为 false）就在调原函数之前返回——和游戏自己对 `Mode == Dead` 的提前返回一样，计时器不走；不写任何游戏状态。签名找不到时只记一条警告、功能关闭。复活 / 重置 / 停战后照常呼气。
- 死亡时停 BGM（2026-12-06，用户提出；Effects → Sound → “Stop music while you are down”，新装默认开，2026-12-06 用户决定；已存的设置不变）：只写游戏自己的 BGM 静音开关（System 配置 `IsSndBgm`，UInt，1 = 静音，经 Dalamud `IGameConfig`），不打内存补丁。效果是静音不是暂停：曲子在后台照走，恢复后从当时进度继续。状态机 `Effects/DeathMusicMute.cs` 每帧按“开关开 + 模拟进行中 + 玩家 `IsAlive` 为 false”判定，只撤销自己造成的静音：倒下前已静音不动；倒下期间用户自己改了以用户为准；复活 / 重置 / 新战斗 / 停战 / 关开关 / 登出 / 换区 / 卸载都恢复。游戏若在静音期间崩溃，`IsSndBgm=1` 会留在游戏配置里（需用户自己取消静音）。

### 敌人行为层 / Enemy Control（2026-11-15）

- 每个敌人每帧只归一层管：被控制 → 死亡 → 抢尸 → 交战 → 巡逻 → 守岗 → 待机（`Ai/EnemyLayer.cs`）。Enemy Control 只覆盖它那一个敌人；被控制的不叫醒别人、不被叫醒；巡逻是每个敌人自己的状态（用户裁决，`43c4c3d`）。
- Enemy Control 只在胜负已分（我方战败，`OutcomeDecided(false)`）后才接管；主角死亡不算分出胜负。接管对象：尸体被抢 → 抢尸者；否则凶手（按 EntityId 记、接管前核对存活）；都不行就不接管。Control killer 关时谁都不接管（用户裁决，`43c4c3d`）。
- Enemy Control 的“生成一只怪来控制”已删除（用户裁决）；退役键 `EnemyControlSpawnOnDeath`、`EnemyControlModelId`、`EnemyControlModelNameId`。
- Enemy Control 只做“控制一个敌人”：附身、移动、镜头跟随、放开、抓住尸体（grab）。Swarm（选中的敌人跟随、爬上尸体踩踏、阵型）已删除，用户用过、效果不好（2026-11-15，用户裁决）；退役键见 `Configuration.cs` 的 `RetiredOptionNames`。
- 更正（2026-11-21）：2026-11-15 那次（`1e61073`）只该删 Swarm 和 Swarm 踩尸体；手臂姿势覆盖（抓取时手动转动敌人上臂/前臂骨骼）是误删，用户的抓取档案依赖它，已按 `a712651` 原样恢复（设置、档案 13 个字段、界面、运行时），13 个键移出 `RetiredOptionNames`（2026-11-21，用户要求）→ [ENEMY_CONTROL_GRAB.md](ENEMY_CONTROL_GRAB.md) §2 第 9 条。误删期间载入并保存过的配置已把档案里的手臂字段丢掉（用户的配置就是这样；2026-10-25 的备份 `CombatSimulator.json.fluids-fix3-20261025-191958.bak` 里还在）。
- 精确抓取点（anchor）：抓取对两端可在 3D 画面里点模型选点（不做部位列表），存为拥有那块皮肤的骨骼 + 骨骼局部偏移/法线；敌人点的骨骼在别的生物上不存在时退回手/后备骨骼链并丢掉偏移；两点开始时相距远照样用现有拉入；第一版只约束位置；库 0.1.0-beta.4 的 `CreateGrabConstraintAt`（2026-11-15，用户裁决）→ [ENEMY_CONTROL_GRAB.md](ENEMY_CONTROL_GRAB.md) §3。没设点的对行为不变。
- Drag control 是 Enemy Control 窗口里 On death 下拉下面的独立勾选框（`EnemyControlDragControl`），可与 Control killer 同时开（用户裁决：两者不互斥，附加功能风险自担）；On death 下拉仍是 Nothing / Control killer（`EnemyControlControlKiller`）。同日开发版存过的数字 `EnemyControlOnDeath`（0/1/2）迁移回两个开关后退役。Drag control：与 Control killer 同一时刻（判负且玩家倒着）起，鼠标左键拖动任意正在模拟的身体；抓哪根骨骼由射线对刚体实际形状的精确命中决定（人形骨架的软组织、布料刚体被穿过），用库现有的 `CreateGrabConstraintAt` + `UpdateGrabTarget`，库不改（2026-12-13，用户要求，方案由协调者定）→ [ENEMY_CONTROL_GRAB.md](ENEMY_CONTROL_GRAB.md) §5。
- 生成点、岗位、巡逻点都吸到我方能走到的网格块上（从候选点向外逐圈搜，首次进人群最远 96 m，重新进人群 20 m/12 m）。

### 相机 / 过场镜头（2026-11-15）

- 过场跟拍镜头不写矩阵：在 `SetCameraLookAt` 钩子里原函数返回后把眼位/注视点写进调用方缓冲区，游戏自己出矩阵（反汇编确认，`f22c0f3`）。无滚转。
- 库发布：`release` 环境当前不要求审批，推 tag 即发布（beta.3 于 2026-11-15 直接发布）。

### 服务器安全屏障（2026-11-15）

- 屏障 = UseAction + UseActionLocation + SetHardTarget 三个钩子（`Safety/SafetyBarriers.cs`）；所有开战/生成路径只查这一处。屏障失效时：生成假角色一律拒绝（界面弹 Safety Barrier Down、命令拒绝、生成器底层也拒绝）；只有硬目标保护失效时才允许 Start Anyway。
- UseActionLocation 也拦：假目标一律拒绝；战斗中没经过 UseAction 的战斗技能丢弃；钩子异常时战斗中吞掉不放行。
- 玩家在模拟中死亡/待戮时冻结本地玩家位置/朝向（`MovementBlockHook.IsBlocking`，`CombatEngine` 死亡/被俘置 true，复活/重置/停战置 false；2026-11-15 恢复）。原因：此时 Enemy Control 用 WASD 驱动凶手，同一组按键也会让玩家本人经 `SetPosition` 移动；`386fc4a` 去掉冻结后立刻出现“控制敌人时玩家也在走”。代价：冻结期间服务器对本地玩家的位置校正（击退、位置同步）也被吞掉。死亡姿态由布娃娃写 DrawObject。
- 假角色只在战斗进行中且屏障完好时可选中，否则不可选中（`Safety/FakeActorGuard.cs`）；这也意味着停战后在 GPose 里点不中它们。游戏的硬/软/焦点目标一旦是假角色就当帧清掉。

### 脱装 / 分离时机（2026-11-22，用户裁决）

- Armor Detachment 触发：Off / On KO（倒地当下）/ On ragdoll activated（该角色布娃娃物理开始时）；“每次受击”删除。设置 `KoStripTrigger`，旧键 `KoStripEnabled`/`KoStripOnHitEnabled` 迁移后退役。
- 重置把脱下的穿回去（2026-12-13，用户裁决）：战斗重置（含停止）时，`KoStripController` 把它脱掉的槽位（物品 + 染色）写回仍是同一个活体的角色——玩家、跨重置保留的队友、不重建的敌人；队友复活时同样写回。只写回“仍是脱掉后那个样子”的槽位，期间被换过的不动。换区、登出、卸载不写任何角色。玩家逐槽经 Glamourer `SetItem`（带 Once）恢复，不整套 `ApplyState`、不 `RevertState`。
- 队友 / 敌人的脱落不经过 Glamourer，一律直接写 `DrawData`（2026-12-13）：Glamourer 的状态按角色标识保存、角色销毁后仍在，同种 NPC 再生成会继承。
- 脱下的衣物跟随的是“仍在对象表同一槽位的同一个角色”（`DismembermentController.FollowedSource`，每帧核对），玩家、队友、敌人同一条规则；角色没了或穿回衣服后，挂着的衣物松开自由掉落，不销毁。撕裂 / 重蒙皮 / Penumbra 隔离 / 网格贴身碰撞仍只给玩家（2026-12-13）。
- 分离 Timing：On death（默认，死亡当下；身体上的部位在布娃娃开始前由插件逐帧收起）/ On ragdoll activated。设置 `DismemberTiming`，玩家与敌人共用。
- Armor Detachment → Removed pieces 第三项 Break apart（2026-12-07，用户批准“方案 1”；默认不开）：上衣/下装按骨骼区域撕成几块，每块一个辅助角色，接缝按骨骼分界（接受跨界三角形被压扁）；半脱挂时只有躯干/腰那块能挂，其余撕下掉落；辅助角色不够时整件掉落 → [GARMENT_BREAK_APART.md](GARMENT_BREAK_APART.md)。
- “Body / Legs” 下拉删除（2026-12-07，用户裁决）：上衣/下装一律走“半脱挂在身上”（GarmentTether）；勾了的部位留在身上并等身体静止后再挂，什么都不勾 = 脱下当时立刻整件滑落（不再等身体静止）。“Drop when the body settles”及其滑移（slip）代码同批删除。旧键 `KoStripClothHoldPreset` 一次性迁移后退役：存的不是 Half off（5，旧 4）→ 上衣、下装勾选全清空；存 5 的保留勾选；新装保持默认勾选 → [REAL_ATTACHMENT.md](REAL_ATTACHMENT.md)。

### 死亡引导（2026-11-22，用户裁决）

- Ragdoll 页签 → Ragdoll Trigger 新增下拉 **Death guidance**（Auto / Limp / Knee buckle / Hold the legs / Hold the pose / Slow slump），取代 “Guided Collapse” 折叠栏（勾选、黄字提示、“Start at once” 按钮同批删除）；“Ragdoll starts” 和延迟滑条不变；玩家、队友、敌人同一个设置 → [RAGDOLL_DEATH_GUIDANCE.md](RAGDOLL_DEATH_GUIDANCE.md)。库 0.1.0-beta.5（`PoseHold`）。
- 设置 `RagdollDeathGuidance`（插件枚举，存数字）。默认 Limp，用户在游戏里认可 Auto 之前不改默认；旧 `GuidedCollapse.Enabled` true → Knee buckle、false → Limp（用户保存的是 false → Limp），旧键迁移后退役。交给库时 `GuidedCollapseOptions.Enabled` 恒为 false（Knee buckle 档自己启动跪下，且只在站着时；两个都开会启动两次）。
- “膝盖和小腿基本不动” = 腿部关节保持角度（摩擦式：马达力矩上限调高、软度 0，超过就滑、停在滑到的位置；不是弹簧）。Knee buckle 原样保留为一档，只多了“物理启动时站着才启动”。
- 库实现相对设计的四处偏离（按离线结果）：① 保持到被碰为止（抓取立刻结束；打 / 踢 / 踩 0.3 s 内放开），不按时间放完——撤掉保持会让没躺稳的身体很久以后再塌一次；② 地面保持用有上限的速度马达（小腿和脚对世界的摩擦，0.5 × 体重），不是硬约束；③ “支撑侧取较重一边”的力矩单位关掉（蹲着的身体会像雕像一样站住）；④ 两个 Hold 档在站着启动时不起作用（同样会成雕像）。
- 离线结论（97 份录制 × 3 个启动点 × 6 档，门槛 = 动能尖峰和静止后再动不比 Limp 多）：躺着启动 Hold the legs 过门槛且腿型、漂移都好于 Limp；跪 / 蹲启动小腿留住了（41 / 74，Limp 5）但更抖、身体向前折，不过门槛；Slow slump 保住倒向但略抖（站、正在倒不过）；Knee buckle 数值没动，站着启动仍然抖（不过）；Auto 四类起始状态里三类不过——所以默认 Limp。数值待 P3 用 `Tests/RagdollReplay --what-if` + `Tests/DeathShots guidance` 调。

## 3. 教训与死路

### 流程

- 2026-12-06：**“倒下时把整个身体框住”靠后退来实现，用户看到的只是“镜头太远”。** Focused / Focused (self) 离线指标（全身在画面里 44% → 96%）很好看，游戏里却被否决；df8703b 的收紧后退（近机位开头 2 s 后退 1.9 → 0.7 m）在游戏里看不出差别。用户在意的是“镜头落后于倒下”，不是“身体是否完整在画面里”：先问清楚观感上的问题是什么，再选指标；同一个问题换参数收紧不如换机制（Follow：带着走而不是退远）。
- 2026-11-22：**用户没有明确答复的建议不是裁决，更不是删除现有功能的依据。** 自动死亡镜头“取代 Directed 死亡构图”只是协调者提的方案，用户没有说过同意；据此删掉了用户在用的构图、控件和设置（保存的值也在插件保存时被清掉），用户进游戏后要求全部恢复。删除或替换现有功能之前，要有用户对“删掉 X”这件事本身的明确答复；新功能先并存（放在新的模式 / 选项下），等用户看过再谈替换。
- 2026-11-22：**倒下那一刻无法预知脸和身体最后朝哪边，所以镜头自动选边只能是“先摆好、再纠正”。** 自动死亡镜头先后做过：开始时按身体正面选边、静止时重选；“能不动就不动、要动取最近”；按脸的朝向选（Side preference，脸取自头骨相对绑定姿态的旋转）。离线指标每一版都达标（静止时脸在相机一侧 87–91%、无硬切、换边缓动），用户在游戏里的结论是“不太行”：相机先摆好一个位置，身体落定后又转过去纠正，不流畅。布娃娃的最终姿态取决于之后几秒的物理，开头任何一次选择都是猜。结论：水平方向交给玩家（现行决定见 §2“自动死亡镜头”第一条），程序只做不需要预知的事（跟主体、仰角、距离）。不要再做“预测最终朝向”或“静止后自动转到正面 / 脸”的方案；要做也只能是玩家主动触发的动作。
- 2026-11-22：克隆角色的外观必须取正在渲染的 Human（`Customize` + `EquipmentModels`），不能用 `CopyFromCharacter` 复制的游戏数据：Glamourer 只改渲染模型，换种族时克隆会变回换装前的真实角色；同步判断“绘制对象 N 帧没变”不核对结果。分离部件、护甲克隆同一条路径。

- 2026-11-15：RagdollReplay 的 synthetic 第一轮录像从不删除，%TEMP% 堆了 37 GB 把 C 盘写满，回放出现截断录像（"bad magic"/"ends after"）的假差异；已修（`57e5250`）。跑大批回放前先看磁盘。
- 2026-11-15：视图矩阵布局匹配写相机的方案从来没匹配上（误差 1.0/4.2），过场镜头一次都没写入；先看日志里的 WRN 再下结论。

- 删除或改动选项前先读用户保存的值（`%APPDATA%/XIVLauncher/pluginConfigs/CombatSimulator.json`），不要假设是默认值：Damage Multiplier 默认 1.0，用户实际是 5.0（2026-11-15）。

- 2026-11-13：旧移动逻辑留作“离网格时的退路”，浮空和队友走出桥外正是这条退路造成的 → 重写就删干净。
- 2026-11-11：地面贴合（飞行下压成跪/爬）五轮离线指标全达标，游戏内被否决，整体回滚 `330a527`；程序化姿势类需求离线指标不能当验收，别重做，除非用户重提。
- 2026-10-25：视觉/物理一次叠多项改动又不对照旧版，修好一处坏了三处 → 先跑旧版基线，新版各项不低于基线再交付。
- 2026-10-25：“只有 X 能用”本意是“只留 X”，被当成 bug 去改，引入新回归。
- 2026-10-25：嘲讽哑掉的真因是“只剩一个敌人时 Enemy Control 自动附身凶手”，推理了两轮才去看日志 → 先读 `dalamud.log` 里的实际场景再推理。
- 2026-11-13：抢尸 2 s 就完成但没人被抓起，日志显示布娃娃 3.8 s 才启动 → 依赖布娃娃的动作要等布娃娃（`244246f`）。
- 2026-10-25：合并和编译串在一条命令里，冲突标记被打进 DLL 的嵌入资源 → 合并后先确认没有 CONFLICT 再编译。
- 2026-07-04：migration 别复用已经被消费过的标志位（`KneeHingeStiffnessMigrated20260704`）。
- 工具：PowerShell 连续两个 `-match` 会覆盖 `$Matches`，用 `[regex]::Match`；源码是 CRLF，sed/perl 多行替换会损坏文件，用 Edit。Git Bash 里单行的 `sed -i` 也会把整份 CRLF 文件写成 LF（2026-11-22），同样别用。

### 物理 / 布娃娃

- 2026-11-13：所有停放的碰撞体放在同一点 → 全部重叠，宽相位 N² 配对，20 具尸体 1–2 fps；改为各自停放点后每具 32.7 → 0.3 ms（`c74bfc7`）。
- 2026-07-11：停放（Y = -9999）的运动学碰撞体搬回时被有限差分成约 60 万 m/s，尸体飞上天；`ClampVelocities` 在 `Timestep` 之后才跑，拦不住 → 永远不要从瞬移过的姿态差分速度。
- 2026-07-11：尸体被抛远后消失，现成的跟随写入本来就有效，代码里一条“这个方法没用”的错误注释害人绕了四轮；已证伪的五条路：伪造 `Object.Position`、伪造 `Skeleton->Transform`、强制 `ShouldDrawGameObject`、放大 `ComputeSphereBounds` 返回值、用 `DrawObject.IsVisible` 判断是否渲染。
- 2026-07-31：骑乘中死亡（玩家是 `Attach.ExecuteType == 3` 的子对象）放弃修复，尖端 `948cd3d`；四条死路：`SetMode(Normal)` 不解除 attach；写 `ExecuteType = 0` 8 ms 后被写回且整个角色不渲染；排除坐骑碰撞纯属破坏；幻影替身尸体在死亡管线里处处要重接。
- 2026-11-11：旧的“自动网格拟合”从未生效（日志恒为 `accepted 0/18`），它只采 `obj/body` 接缝件，身体表面在装备槽 1–4。
- 2026-11-11：凸包第一版手臂乱飞，因为离线测试没开自碰撞 → 离线测试要和游戏一样开自碰撞。
- 2026-11-11：真实地面给每个布娃娃都建，每块 2–17 ms，每个死亡敌人都要付 → 只给玩家（`e975f7b`）。
- 2026-11-13：近战里 2.5 m 内有碰撞体移动就唤醒尸体，结果所有尸体每帧都在算；慢帧追赶让慢帧更慢（`82e5542`）。
- 2026-07-04：swing-twist 在父骨系分解，大摆动下系统性低报扭转，弯着的膝盖拧 180° 测出来≈0 → 必须在子骨局部系分解。
- 2026-07-04：阈值 + 冷却的扭转救援实测失败（`afb4d3d`），软 TwistLimit 在 ±180° 回卷后反向锁死 → 改每步投影。
- 2026-07-04：只用四向基本帽会在对角方向膨胀（M 字腿从“前 + 外”角落漏出）→ 方向帽 ≥3 向时都要考虑对角。
- 2026-07-04：解剖铰链轴/ROM/人体测量质量三项实测：膝盖向前反折、整体弯折过大 → 默认关；重启这条路线前先解决超伸侧失守。
- 2026-07-03：给同一对刚体堆约束越过 BEPU 批次上限 64，fallback batch 移除运动学接触时 NRE（`SequentialFallbackBatch.RemoveOneBodyReferenceFromDynamicsSet`）→ 加约束前先算骨盆等共享刚体的批次预算。
- 2026-07-08：BEPU 删刚体前没先删约束，静默腐坏，几十秒后在休眠岛遍历时 AV。
- 2026-12-05：限位的参考方向必须跟父刚体走。参考姿势铰链帧存在子骨（前臂）局部系：轴绕自身转不动所以没事，折叠方向会随关节自己的屈伸转 → 肘的超伸墙每次激活都离前臂 75.5–77.5°（582 个肘无一例外），肘只能再弯不能伸直（抓起时“僵在一个角度”）。`0e2340a` 的离线对照没看出来：末态偏离变小被当成了改进 → 末态“离交接姿态更近”不等于更好，要单独看关节能不能走完它的行程（肘弯曲 起始→最小→结束）。
- （日期不详）ORZ 死亡姿势膝肘冻结，根因是折叠止挡轴取自初始姿态（`-forwardWorld`）→ 改用父段方向测弯曲角。
- 2026-06-27：关节轴由死亡瞬间姿态 `Cross(thigh, shin)` 推导，近乎伸直时数值退化，左右膝轴不对称。
- 2026-12-06：肘“僵在一个更小的角度”不是上一次修复的残差，而是 6 月就有、88a937c 精简 UI 后永远开着的肘/膝伸直伺服（力矩上限 200，前臂自重力矩只有个位数 N·m）：交接后 0.33 s 内把弯着的肘拉直，之后整条手臂是一根棍（抓着摆动时肘最大弯曲中位数 6–8°，去掉后 22–34°）。`0e2340a` 的错墙把它挡住了，所以当时看到的是“锁在约 90°”，墙修好后才露出来；修复前它同样存在。教训：① 一个限位修好后，先查它原来挡着什么；② 库里注释写“仅在某设置打开时生效”而设置已被删掉的地方，等于永远生效，删设置时要把这种注释和默认值一起核对；③ 离线对照里“肘末态弯曲中位数 5°”曾被当成“肘自由了”的证据，其实是伺服的落点——“全部收敛到同一个值”本身就该起疑；④ 这个伺服同时是剩余的开头手臂踢动的主要来源（站姿起始 7.4 → 0.1 rad/s）。
- 骨骼自身的坐标系不能决定铰链轴。前臂骨带旋前/滚转时，前臂携带的轴仍垂直于前臂，但不垂直于上臂，最小弯曲角
  = |90° − 轴与上臂夹角|。20261206-105501-001 右肘为 42.5°，前臂被锁在 47.5° 以上，没有任何限位顶住、也没有伺服。
- 改成上臂携带同一根轴是死路：那只前臂离铰链平面 45°，第一帧就被甩进去（49.9°→26.2°）。
- 之前否定“旋前导致轴歪”的假设是错的。依据是旧的 97 份录像，而那批录像里前臂几乎不扭（躺/落起点离面 ≤0.5°）。
  样本里没有的姿势，不能用样本去否定；结论只能写“在这批数据里没出现”。
- “伸直中位数 5°”曾被读成肘关节自由，其实是伺服的落点。读指标前先确认是谁把它推到那里的。
- 重放工具拒绝开发版录像（私有模块、非 PUBLIC_BUILD、未驱动 TryGetNpcTraversalRootHeight）。绕过后逐位一致，
  可证明游戏里跑的确实是新库。补丁建议见 ragdoll-replay-dev-build.patch（未应用）。

### 构建 / 配置

- 2026-11-29：`Tests/RagdollReplay` 不编译插件，它引用 `%TEMP%\AdvancedRagdollReplay\plugin` 里已有的 `CombatSimulator.dll` / `AdvancedRagdoll.dll`；那里是旧版时回放的是旧代码，65/65 说明不了新改动（这次第一轮就是这样）。回放前先 `dotnet build CombatSimulator -c Release -p:DefineConstants=PUBLIC_BUILD -o %TEMP%\AdvancedRagdollReplay\plugin`，并核对那里 `AdvancedRagdoll.dll` 的版本。
- 2026-11-14：游戏的热重载只监视 `CombatSimulator.dll` 的写入；被引用的库若生成引用程序集，只改库里的方法体不会重写插件 DLL，游戏不重载 → 库项目设 `ProduceReferenceAssembly=false`（`fa89b5a`）。（2026-11-14 起插件改引用 NuGet 包，这条只在库还是同仓库项目引用时有意义：包里的 DLL 只在升版本时变，升版本会重新编译插件 DLL，游戏照常重载；库项目里的这个设置留着无害。）
- 2026-11-14：命令行的 `-p:DefineConstants=…` 会传给被引用的项目并顶掉它自己的编译常量 → `ProjectReference` 上加 `GlobalPropertiesToRemove="DefineConstants"`。（改引用 NuGet 包后不再适用：包是编好的 DLL。）
- 2026-11-14：用户配置按“类型名, 程序集名”保存（`$type`），写进配置的类型换了程序集，旧配置就读不回来 → 这类类型留在插件程序集里。
- 2026-11-14：用 `-p:DefineConstants=PUBLIC_BUILD` 验证公开构建时要加 `-o <仓库外目录>`，否则会覆盖游戏正在加载的 `bin/Release`。

### 游戏数据 / 逆向

- 2026-12-14：**Hyperborea 的 `Utils.Revert` 不清 `SavedZoneState`，也不关自己**（反编译 1.0.1.3：只回到 `SavedPos`、必要时 `LoadZone` 回存的区域；勾选框取消时才清 `SavedPos` / `SavedZoneState` 并关防火墙）。所以 Bail 发出 Revert 后若插件被热重载，Hyperborea 会一直开着、留着回程点；旧代码的等待把这种状态当 “Unavailable” 等 180 s，期间 Bail 禁用。现在：等待 15 s 无进展即停、Bail 任何状态可用、加载时按 AppDomain 记录接管或续做 Bail（[FIGHT_ONLY.md](FIGHT_ONLY.md) §4，`Tests/SceneTravelGuard`）。

- 2026-12-14：大型任务的数据。`InstanceContent.BNpcBaseBoss`（Lumina 的名字）对大型任务其实是 `BNpcName` 行号，不是 BNpcBase（巴哈姆特、亚历山大、欧米茄的 Boss 只能从这里来）；伊甸以后用副本目标文本 “Defeat X”；伊瓦利斯以后的联盟大型任务两样都没有。竞技场位置：`Level` 类型 51 标记，或 planmap 的 `LVD_boss<N>` 图层（N 就是第几个 Boss）。零式和普通版共用 `TerritoryType.Bg`。主线顺序是 `ScenarioTree.Unknown0`。vnavmesh 缓存里有一部分是旧格式（“Incorrect header”），读不了的地图无法校验落点。校验落点时要用最终写进代码的（四舍五入后的）坐标再查一次：在网格的台阶边上取整到 0.25 m 的高度会查不到地面。

- 2026-12-13：**用 actor VFX 摆游戏 omen 摆不准（已删，别重做）。** 插件一侧的变换和轮廓/命中判定完全同源（`TelegraphShape` 的 Origin、游戏 yaw、半径/半宽×长度），偏差不在数学上：omen 是 `actorVfxCreate` 绑在本地玩家身上的 actor VFX（静态 VFX 没有 collection，装 Penumbra 时连原版路径都加载失败；绑施法 NPC 又有别的插件崩的先例），游戏每帧按所有者重摆 actor VFX，而我们在 Framework.Update 里写的 Position/Rotation/Scale 早于游戏的 VFX 更新，写了不算数——这正是旧验收单（`docs/acceptance/monster-skills.md` §3）列为“未验证：可能贴到玩家身上”的风险。另有两处从没核实过：`general02f` 直线 omen 是从原点起还是居中、扇形文件是否要额外 yaw。离线测试只能证明我们写的变换对，证明不了游戏最终画在哪，所以删除而不是再猜。若以后要原生 omen，得走游戏自己的施法地面标记路径（或在游戏 VFX 更新之后写变换的钩子），并先在游戏里实测位置。

- 2026-12-13：任务战斗的敌人数据。旧表 `QuestBattle` 的早期行（约 ≤152）在 `QuestBattleParams` 里给出 `Level` 行（Type 9，`Object` = BNpcBase），可以直接读出阵容；之后的行和全部 `InstanceContent` 类型 7 的单人任务，敌人只在服务器上，客户端的 lgb 里没有 BNpc，`Level` 表里也没有。能用的线索只有：副本目标文本（`InstanceContentTextData` 的 “Defeat X”）、任务日志文本、脚本键里的罗马音名字，再靠 BNpcBase 编号相邻（同一场战斗的角色连号）和同期内容的编号范围定位。`BNpcBase.Battalion` 0 = 友方，4–7 = 敌方（少数例外）。名字表里挂了几百个名字的通用行（9020、6358）是服务器直接下发外观的占位，不能当模型用——5.0 以后不少任务 Boss 只有这种行，所以收录不了。人类角色的 `ModelChara` 是 0，是有效行，别当成“没模型”过滤掉。生成和校验脚本没进仓库，判定规则写在 `Tests/QuestBattle/GameData.cs` 能复核的范围内。

- 2026-12-08：角色画出的大小 = `DrawObject.Scale` × CharacterBase `+0x2A0` × `+0x2A4`（骨架根缩放，游戏 0x43DA30）。`SetupBNpc` 已经按 BNpcBase.Scale 调 SetScale 虚函数：写 `GameObject.Scale` 并复制进 `DrawObject.Scale`（命中半径跟 `GameObject.Scale`），同时写 `CharacterData.ModelScale`（这时还没有 draw object，`+0x2A4` 由游戏建 draw object 时自己定）。所以生成怪不能再往 `+0x2A4` 写一遍（f7f7b4a 照 ActorMorpher 写了，怪物成了 Scale²）。证据：反汇编 2026.11.25 版 SetupBNpc 0x8D3630 → SetScale 0x89AC30 → 0x89B380。

- 2026-11-22：寒冷地区的呼气白雾不是动画，是 VFX（行 301 `wh_breath00f` / 478 `wh_breath01f`）：VfxContainer 的每帧函数每 2.5 s 重新生成一次，生成后不存进容器的槽位，唯一的停止条件是主人 `IsDead()`（`Mode == Dead`）。所以删除已有实例、冻结动画槽位都停不住它；早先的 `ed61fda`（`SetMode(Dead)`）/ `a21dff9`（把附加 / 嘴唇 / 叠加槽速度清零）处理的是呼吸动画，不是这个白雾。正解是在这个函数入口按模拟死亡提前返回（见 §2“特效 / 语音”）。
- 2026-11-01：Lumina 的 `MdlFile` 解析当前 v6（0x01000006）模型会抛异常 → 用 `RagdollController.TryReadModelGeometryData(byte[])`；`MtrlFile`/`TexFile` 正常。
- 2026-11-01：NPC 布娃娃是延迟订阅 `OnRenderFrame` 的，挂在它上面读姿态拿到的是动画姿态而不是布娃娃姿态。
- 2026-11-10：地面 raycast（材质位 `0x4000`）永远打不到水面；水面是材质位 `0x8000` 的碰撞体。
- 2026-07-25：人形怪判定三条死路：`ModelChara.Type` 不是双足标志（Zenos 等在 Type 3）；Type 1 裸 `ModelCharaId` 生成是无贴图 A-pose；运行时签名骨骼分不出四足（前腿也叫 `j_ude_*`）。正解：读 sklb，看拇指 `j_oya_a_*`、武器挂点 `n_buki_*`、`j_sebo_c`。
- 2026-07-25：demihuman 没有身体网格，只写 `ModelCharaId` 会隐形，必须补装备；固定模型 ENpc 跑 `CopyFromCharacter` 克隆会把攻击动画弄没。
- 2026-07-20：`AttackType≠0 && CanTargetHostile` 会漏进 0 伤害的功能 oGCD → 必须加 `ActionCategory ∈ {Spell, Weaponskill}`。
- 2026-07：技能职业和角色 `ClassJob` 对不上时动画解析不出来，只有 VFX、人不动。
- 2026-06：招架音效死路：TMB 里没有声音条目；VFXEditor 的 `InitSound` 是编辑器预览路径（且签名是调用点不是函数入口）；`PlaySpecificSound` 只能压掉正在播的声音，不能凭空播出声音。
- 2026-06：Action Mode 曾在起手时播挥击、结算时 `playVisual:false` → 动画对不上且丢了命中音和受击反应（这些和挥击绑在同一调用里）。
- 2026-07-03：接管位置的 2D 移动器会和游戏每帧拉扯 → 用原生移动 + 投影。当时的结论“本地玩家移动不经过 `GameObject.SetPosition`”不成立（2026-11-15 更正）：玩家死亡/待戮、Enemy Control 驱动敌人时，WASD 让玩家移动正是经过 `SetPosition`——`386fc4a` 据此删掉 `IsBlocking` 后，玩家随 WASD 一起移动（回归），恢复冻结即修好。别再据“玩家不走 SetPosition”删这层冻结。
- 2026-07-03：死亡相机跟踪被踢走的尸体要读 BEPU 刚体位置，骨骼 `ModelPose` 停在死亡点。
- 2026-10-24：`vo_line = 8200000 + NpcYell.RowId` 是错的；真实映射是分块常量偏移；`374680e` 第二轮配对混进错误声音已撤销，`proven-v6` 配对不可信。
- 2026-10-25：台词分类按英文判断导致意思错乱（「さてここからだ」被当击杀台词）。

### 护甲脱落

- 2026-12-13：**给别的角色调 Glamourer 的 `SetItem` 会为它建一份状态**（`FindState` 会创建），按角色标识保存、角色销毁后不删；同标识的新角色基础装备没变时直接套用。带 Once 只是把来源标成 manual，状态照样留着。对 NPC 的外观改动直接写 `DrawData`。
- 2026-12-13：`8780a75` 给“全勾住的衣物”加了“跟随对象没了就销毁”，而跟随对象的读取当时只认本地玩家 → 队友 / 敌人的衣物武装后下一帧就被销毁（默认配置必现，无日志）。按“是不是本地玩家”分支的地方，加新角色类型时要逐个核对。
- 2026-12-13：目录 NPC 队友（`AdoptNpc`）没有 `OriginalEquipment`，旧的“重置 / 复活恢复装备”对它们是空操作；`OriginalEquipment` 现在只属于 `DevCompanionAppearanceVariant`（克隆队友），护甲脱落的恢复在 `KoStripController` 里。

### 崩溃分析

- 2026-07-09：dump 只能证明崩在哪，不能证明谁写坏的；骨架链表 `next=0xFFFF` 的崩溃其实是我们在渲染钩子里调 `NotifyTransformChanged` 造成的。
- 原生 AccessViolation 在 .NET 里 `catch {}` 抓不住，读游戏内存前必须先判空。
- 方法：Store 版 WinDbg 自带 `cdb`；先清空 `_NT_SYMBOL_PATH`；`-c` 用单行分号分隔；`.ecxr` 切到异常上下文；Dalamud 默认 minidump 不含堆，要读崩溃对象得改 full dump。CLR 崩溃日志的托管栈直接给出行号，比原生 dump 好用。

## 4. 待游戏内验证

按领域列出。验证过的从这里删掉，结论写进 §2 或 §3。

### 2026-12-14 批次

- [ ] **战斗中自动拔刀并保持（工作区改动，`feature/gear-drop-tuning`）**：模拟进行中玩家收着武器时，招架、攻击（Action Mode 的轻攻击 / 技能 / 普攻，被私有模块替换成表情的那次不算）或被敌人打中（打中后还活着）都会拔刀，而且之后一直拔着，不再像以前那样招架完 0.83 s 自动收回。走游戏自己的拔刀（`UIState.WeaponState.SetUnsheathed`，和按“拔刀/收刀”键同一条路，会发给服务器）；招架 / 攻击用 instant（自己的动画马上播），被打中用带拔刀动画的版本。死亡、布娃娃、被俘、骑乘 / 坐下 / 事件中不拔。规则 `CombatSimulator/Action/PlayerWeaponDraw.cs`，测试 `Tests/PlayerCounter`。要看：① 收刀状态开始模拟，被怪打一下：播拔刀动画、进战斗站姿，日志 `WeaponDraw: hit by an enemy; drawing the weapon for the rest of the fight (with the draw animation; on the model …)`；如果写 `pending` 之后又出现 `the game's draw had not shown after 1.0s; shown drawn by hand`，说明游戏的拔刀没生效、只改了模型标志（届时告诉协调者）；② 收刀状态按招架键：举盾姿势里武器在手，姿势结束后武器不收回，日志 `WeaponDraw: guard; …`；③ 收刀状态攻击：日志 `WeaponDraw: action N; …` 或 `auto-attack; …`；④ 战斗中自己按键收刀，下一次招架 / 攻击 / 被打又拔出来；⑤ 打开了游戏“自动收刀”的话，战斗中站着不动超过它的时间也不收（插件每秒延长计时）；⑥ 停止 / 重置模拟后回到开打前的状态：开打前收着的，日志 `WeaponDraw: the weapon was sheathed before the fight; sheathed through the game.`，之后按一次拔刀键就拔出（不需要按两次）；开打前拔着的保持拔着；⑦ 原地复活 / 被俘释放也会按开打前状态收刀（沿用原有恢复逻辑），下一次挨打再拔。

- [ ] **Fight Only：大型任务、补齐副本中间 Boss、按游戏顺序排列（工作区改动，`feature/gear-drop-tuning`）** → [FIGHT_ONLY.md](FIGHT_ONLY.md)：War Selector 页签 → Fight Only 卡片。① 右下拉最后多了 “Raid”：67 层 / 场（巴哈姆特 4、亚历山大 9、欧米茄 10、伊甸 12、万魔殿 11、阿卡狄亚 11，联盟大型任务的最终 Boss 10：水晶塔 Syrcus Tower、伊瓦利斯 3、尼尔 3、神话 2（Aglaia、Euphrosyne）、Jeuno）加 18 个联盟 Boss 房间（例 “the Royal City of Rabanastre - Boss 1: Mateus, the Corrupt”）；选几场（例 Eden's Gate: Resurrection、AAC Heavyweight M1、the Orbonne Monastery - Boss 2: Agrias）点 “Fight on event map”：落在竞技场地面上（不掉落、不卡墙），日志 `Scene: Fight Only battle=… map=event`、`QuestMap: landing`；人工给名字的联盟 Boss（Orbonne、尼尔三场、Aglaia、Euphrosyne、Jeuno 的 Shadow Lord）看模型对不对。② 新增副本房间：the Aetherochemical Research Facility - Boss 3: Igeyorhm（Lahabrea 没有可用模型，只有 Igeyorhm）、Bardam's Mettle - Boss 2: hunter of Bardam、the Fell Court of Troia - Boss 1: evil dreamer。③ 排序不再按字母：All battles 先按资料片，再按剧情（主线按剧情指引顺序，支线 / 职业任务排在它要求的主线之后、按链的先后，副本排在解锁它的任务之后，房间 Boss 1 → Boss 2 → Final）；右下拉选 Dungeon / Trial / Raid 时按任务搜索器顺序（Sastasha → Tam-Tara → Copperbell，Final Coil Turn 2 → 3 → 4）。④ 已有条目的标题、种类和已保存配置名不变（`[CutScene] Dungeon - …` / `Trial - …`），新条目是 `[CutScene] Raid - …`。⑤ 日 / 德 / 法客户端标题与 Boss 名是本地化的。离线：`Tests/QuestBattle` 22605 项游戏数据检查全过（88 个新条目的落点逐个在 vnavmesh 缓存网格上、种类与 `ContentType` 一致、5613 对前置任务顺序）。未收录清单：`C:\PROJECT\cs-quest-research\round3\left_out.txt`（零式 64 场同场地同 Boss 不单列；24 场没有导航网格缓存 / 没有竞技场标记 / 客户端没有 Boss 名；绝境 7 场客户端没有 Boss 名）。

- [ ] **Fight Only 第四轮 Boss（工作区改动，`feature/gear-drop-tuning`）** → [FIGHT_ONLY.md](FIGHT_ONLY.md) §2：War Selector 页签 → Fight Only 卡片。① 新副本房间：Pharos Sirius - Boss 3: Tyrant、Brayflox's Longstop - Boss 3: hellbender、Hullbreaker Isle (Hard) - Boss 1: Sanguine Sirens targirl & … lodeswoman & … gunner；② 水晶塔：Syrcus Tower - Boss 1: Scylla 现在落在 Scylla 的竞技场（以前落在 Xande 的竞技场，已保存配置名不变），新增 Boss 2: Glasya Labolas、Boss 3: Amon；③ Aglaia - Boss 2: Rhalgr、the Copied Factory - Boss 3: Engels；④ 右下拉选 Raid 时新出现 the Binding Coil of Bahamut - Turn 1（Caduceus）/ Turn 2（ADS）、the Final Coil of Bahamut - Turn 1（Imdugud）、Thaleia - Final Boss: Eulogia 与房间 Boss 1: Thaliak / Boss 2: Llymlaen / Boss 3: Oschon（人工给名字，看模型对不对）。点 “Fight on event map”：落在竞技场地面上、不掉落不卡墙，日志 `QuestMap: landing` / `ready`。顺序：Pharos Sirius 的 Symond → Zu → Tyrant → Final；Syrcus Tower Scylla → Glasya Labolas → Amon → Xande；Binding Coil Turn 1 → Turn 2 → Second Coil。离线：`Tests/QuestBattle` 22952 项全过，102 个第三、四轮条目落点在 vnavmesh 缓存网格上。未收录：`C:\PROJECT\cs-quest-research\round4\left_out.txt`。
- [ ] **Fight Only 传送不再卡死（工作区改动，`feature/gear-drop-tuning`）** → [FIGHT_ONLY.md](FIGHT_ONLY.md) §4：War Selector 页签 → Fight Only 卡片。① 重放事故：传到一场事件地图后按 “Bail out”，日志出现 `QuestMap: Bail requested Revert` 的同一瞬间让插件热重载（例如在 Dalamud 的插件列表里重新加载这个 dev 插件）：新实例应打出 `QuestMap: resuming Bail after reload …`，随后 `Bail returned to inn and disabled Hyperborea`，Hyperborea 窗口里的勾自动取消；② 若 Hyperborea 被留在开启状态（例：重载太早没赶上），Fight Only 卡片按钮上方出现橙字 “Hyperborea is still on from an earlier trip. Bail out resets it.”，两个 Fight 按钮变灰（悬停写同一句），“Bail out” 可按，按下后日志 `QuestMap: Bail steps=ResetHyperborea …` 和 `Bail switched Hyperborea off …`（人在别的地图时先 `Bail resets Hyperborea from zone=…` 再回旅馆）；③ 等待卡住时（例：在 Hyperborea 里勾上 bypass 让它启动不了）15 s 后停下：橙字 “Map transfer stopped: … Bail out resets Hyperborea if it stays on.”，日志 `QuestMap: wait timed out …`，之后能选别的条目；④ 等待中 “Bail out” 可按（以前是灰的），按下即取消；⑤ 自己在旅馆里手动打开 Hyperborea 后点 Fight on event map 照常能走。离线：`Tests/SceneTravelGuard` 2241 项（1152 种状态组合下的 Bail、等待上限、加载接管、卸载、事故重放）。等待上限 15 s / 总上限 60 s 为先定值，可调。

- [ ] **Ragdoll Trigger Profiles（工作区改动，`feature/gear-drop-tuning`）** → [RAGDOLL_TRIGGER_PROFILES.md](RAGDOLL_TRIGGER_PROFILES.md)：Ragdoll 页签 → “Ragdoll Trigger” 下面新折叠栏 “Ragdoll Trigger Profiles”（Penumbra 未加载时不出现）。① 第一行 “Now: …” 应写出当前死亡动画的 mod / 选项（例：MocapDeathPack_fixed / 某个选项）和触发方式；② Save、Update、Delete 同一行，没有名字框和 Rename 框；Save 直接用默认名（“<选项> · <触发>”，悬停提示可见），已有相同档案时 Save 变灰且提示写出它的名字；③ 在 Penumbra 里换成别的死亡包选项后，下拉选回刚存的档案：Penumbra 里该 mod 立刻出现临时设置，角色重绘一次，死一次看动画是否为存档那个，日志 `TriggerProfiles: … on (temporary) at priority N` + `done … redrawing the player`；倒地时切换只延后重绘（界面显示 “Set in Penumbra. Your character is redrawn as soon as it is up.”）；Penumbra 界面里该 mod 的永久设置不变（只有临时设置）；④ 选 None：临时设置消失，回到自己的 Penumbra 状态；⑤ 米奥特女（c0801）等非 c0101 种族存档时应记下实际的 mod，不再是 Vanilla；⑥ Ragdoll Trigger 里按 “Now” 后出现提示行，档案预览显示 “(changed)”，Update 高亮；⑦ Delete 是红色按钮，点后弹出确认窗（档案名+灰色摘要，红色 Delete 和 Cancel），Cancel 或关闭不删；⑧ 卸载重载插件后档案仍生效（日志 `putting back`）。

- [ ] **近镜头下的伤害数字（工作区改动，`feature/gear-drop-tuning`）**：Camera 页签 → 顶部 “Camera mode” 下拉选 Duel → “Duel Camera” 折叠栏里 Framing 选 Tight、Distance 拖到最左（“Closest: head to hips”），开战。以前数字锚在头顶上方 0.3 m 再上浮 0.7 m，近镜头下这一点出了画面，`WorldToScreen` 返回 false 整个不画（`Gui/DamageNumberOverlay.cs` 原 135 行）。现在（`Gui/DamageNumberLayout.cs`）：点出画面或在镜头后时，只要角色上半身（锚点下 0.8 m）在画面里，数字就被推回屏幕内（离边 3% 屏高，贴顶时在 8% 屏高的带里继续往上飘）；玩家相关数字（打到玩家 / 玩家打出）在镜头 4 m 内线性缩小，1.5 m 内为 0.8 倍；字号上限：玩家相关 22% 屏高、其他 11% 屏高，所以玩家相关数字始终 ≥ 其他数字的 1.98 倍。要看：① 玩家挨打（红色 “-数字”）和打对手（橙色）的数字都看得见，不被切掉；② 贴顶时仍在往上飘，不是钉死不动；③ 带 “Counter” 的数字字样仍在数字正上方、一起缩放；④ 普通游戏镜头（Camera mode = Game，正常距离）数字位置、大小和以前一样（离线：33125 个正常距离情形位置差 ≤ 0.0002 px、大小差 0）；只有原本贴着/超出屏幕上缘的会被收进来。离线 `Tests/DamageNumberLayout`。

- [ ] **非英文客户端（日文）三处修复（工作区改动，`feature/gear-drop-tuning`）**：日文客户端上看。① 旅馆里打开纪行（The Unending Journey），War Selector 页签勾 “Show battle window in The Unending Journey”，在 “Quest Battle” 窗口选一场带阵容的任务战（例：不審者を追って）→ Play then fight：应正常开始播放，不再显示 “Play unavailable.”；日志 `ReplayProbe: Play requested=… handled=True`（Play 按钮只按节点 id 49 识别，不再比对英文 “Play”）。同窗口的 Enemies: / Allies: 名单是日文。② War Selector 页签 → Fight Only 卡片：列表标题是日文（任务名 / 副本名，例：“天然要害 サスタシャ浸食洞 - Final Boss: ＜日文 Boss 名＞”，中间房间 “天然要害 サスタシャ浸食洞 - Boss 1: チョッパー”，连接词保持英文）；左下拉是 All chapters + 新生エオルゼア…黄金のレガシー，右下拉是 All battles / メインクエスト / サブクエスト / クラス・ジョブ / ロールクエスト / Dungeon / Trial，选项过滤结果与英文客户端相同；搜索框用日文任务名、地图名、角色名都能搜到，英文标题也能搜到。“[CutScene] …” 配置名不变（仍是英文，作为已保存设置的键）。英文客户端：列表、下拉、名单与之前逐字相同。③ 死亡时的 Play Dead 倒地动画：日志 `AnimationController: Resolved 'Play Dead' emote (id=143) -> loop=4799, intro=4798`，不再出现 “Could not find 'Play Dead' emote”。离线：`Tests/QuestBattle` 用游戏数据确认 611 个条目英文显示与原字面逐字相同、日文全部有标题，1164 个角色名英文不变、日文全部解析；Emote 143 的时间轴键是 `emote/loop_emot07_loop` / `_start`。

- [ ] **固定延迟的 “Now” 按钮（工作区改动，`feature/gear-drop-tuning`）**：Ragdoll 页签 → Ragdoll Trigger 折叠栏 → Ragdoll starts 选 “After a fixed delay”，延迟滑条后 “-” “+” 右边新增 “Now”。没有尸体在等固定延迟时按钮是灰的（悬停仍有说明）。要看：① 把延迟调大（例 10 s），死亡后在倒地动画中按 Now：布娃娃立刻接管（下一帧），滑条变成从死亡到按下的秒数（取 0.1 s，0–30 s）；日志 `Ragdoll: started now on 0x… (player's ragdoll) after waiting 2.37s`，随后照常的物理启动日志；② 选了 On ragdoll activated 的 Armor Detachment、Death guidance 等照常在这一刻生效（走的是正常启动路径）；③ 玩家没在等时，按 Now 作用于最近一个死亡、还在等的队友/敌人（日志里是 ally/enemy）；④ 其他还在等的尸体保持各自原来的延迟。实现说明：库（AdvancedRagdoll 0.1.0-beta.9）的等待状态是私有字段，插件用反射读 `elapsed`、换掉 `trigger`、清 `triggerStagger`（`Animation/RagdollStartNow.cs`）；库升级改名时按钮自动变灰，`Tests/RagdollStartNow` 会失败——以后发库新版本时可改成库里的内部方法。
- [ ] **Ragdoll Now 浮动小条（工作区改动，`feature/gear-drop-tuning`）**：Settings 页签 → 在 “Show Fast Combat Toolbar” 下面勾 “Show Ragdoll Now Bar”（默认关），出现一个只有 “Now” 按钮的窄条窗口 “Ragdoll Now”（样式同 Combat Shortcuts / Fast Combat 小条，可拖动、位置记在 ImGui 布局里、右上角 × 关掉即取消勾选）。要看：① Ragdoll 页签 → Ragdoll Trigger → Ragdoll starts = “After a fixed delay” 时，按法和效果与折叠栏里的 Now 完全一样（同一个函数：选玩家优先否则最近死亡、写回 Activation Delay、日志 `Ragdoll: started now on …`）；② 没有尸体在等时按钮是灰的；③ 选别的 Ragdoll starts 时一直是灰的，悬停说明多一行 “Needs Ragdoll starts: After a fixed delay …”；④ 小条高度与其他小条一致、宽度只够一个按钮。
- [ ] **脱落护甲按覆盖部位选物理（工作区改动，`feature/gear-drop-tuning`）** → [GEAR_DROP_LIFECYCLE.md](GEAR_DROP_LIFECYCLE.md) 末节：穿 “Miqo'te Armour (Necklace)” mod，Armor Detachment 勾 Neck 后 Detach Now。① 日志 `GearDrop: coverage slot=6 -> Top …` 和 `KoStrip: preparing slot 10 as Top`，`armed (slot=6, kind=Top, …, hanging=True)`、`GearDrop: cloth slot=6 kind=Top …`；② 这件项链应像上衣一样挂在身上 / 滑落、布料变形，不再是一整块硬雕像；③ 普通上衣 / 下装照旧（日志 kind=Top / Lower）；④ 手套 / 鞋落地后手指、鞋筒随重力和地面轻微塌下（日志 `GearDrop: cloth slot=2 kind=Hands …`、`slot=4 kind=Feet`），看有没有拉伸的三角面或穿地；⑤ 真项链、耳环、戒指仍是硬块（kind=Necklace / Earrings / Ring）。手套 / 鞋布料柔度 `PairedClothLimpMobility` = 0.75 为先定值，可调。

### 2026-12-13 批次

- [ ] **游戏 omen 已删（工作区改动）**：Combat 页签 → Map Enemies 折叠栏 → Enemy skills → Area markers 下拉只有 Drawn outlines / Classic circles，下面不再有 “Outline over omen”；之前选 Game omens 的配置打开后显示 Drawn outlines，敌人范围照常画轮廓，地上不再出现游戏的红色 omen；dalamud.log 不再有 `actor VFX spawned for 'vfx/omen/…'`。
- [ ] **怪物普攻用借来的范围（工作区改动，`dev/integration`）**：打有自家技能动画的怪物（例：蜘蛛 m0001、m0058 魔眼系、m0063 吐息系），普攻时脚下应常出现扇形/直线/自身圆的预兆轮廓（不再总是小圆），形状和那一招动画一致，扇形/直线朝向被打的人；日志每个借用行第一次出现时一行 `Telegraph: …'s auto-attack takes the area of borrowed action …（形状、尺寸、前摇）`。要看：① 站在扇形外侧/背后不挨打；② 招架照常（举盾挡下后队友若站在范围里仍挨打）；③ 前摇只有动画那一下（约 0.3–1.6 s），大范围是否来不及躲、是否太频繁（含范围的家族普攻约八成是范围）；④ 范围是否离谱（大体型 Boss 的扇形加上碰撞半径）；⑤ Combat 页签 → Map Enemies 折叠栏 → Enemy skills → Area markers 选 Classic circles 后普攻回到小圆。
- [ ] **Enemy Control → Drag control**（工作区改动）→ [ENEMY_CONTROL_GRAB.md](ENEMY_CONTROL_GRAB.md) §5：Effects 页签 → Enemy Control 折叠栏 → 勾 Show Enemy Control GUI → “Enemy Control” 窗口，On death 下拉下面勾 Drag control。On death 应仍是 Control killer（用户配置里现存 `EnemyControlOnDeath: 1`，迁回开关）。两者都开时战败后凶手照常被接管，同时可以拖；倒地后再勾选也立即生效。战败且自己倒地后：① 鼠标移到自己或任意尸体上出现小圆点，按住左键拖动，被点中的部位（手、头、脚……）跟着鼠标走，身体其余部分靠关节跟着、有重量、碰地面；② 按住时滚轮把它拉近 / 推远；③ 松手自然落下，不弹飞、不抽搐；④ 鼠标不在身体上时左键照常（转镜头、选目标），鼠标在插件窗口上时点击归窗口；⑤ 被救起、Reset / Stop、换区后不再能拖。已知代价：Drag control 生效期间鼠标停在身体上时右键转镜头和滚轮缩放也被插件拿走；拖动中死亡镜头自己移动时，身体不再正好在鼠标下（鼠标到拖动平面的换算用的是按下那一刻的镜头，防止跟随镜头把身体越带越远）。日志：`DragControl: holding '…'` / `DragControl: let go of '…' (…) after … s; … top body speed … m/s`。数值先定、可调：伺服 4 m/s、30 Hz，目标 4 m/s、牵绳 0.8 m，滚轮每格 8%。
- [ ] **Boss 档敌人伤害 ×2**（工作区改动）：副本/讨伐 Fight Only 里的 Boss（`QuestProfiles` 强制 Boss）、War Generator 选 Strength = Boss 的敌人、Auto 下 `BNpcBase.Rank` = 2 的敌人，打人的数字应是同技能普通敌人的两倍；Boss 档队友不变。离线：Boss 职业套路不还手时每 10 s 造成玩家血量的 117%（动作）/ 305%（classic 测试档），镜像 Boss 3 s 击杀玩家（原 7 s）。看难度是否合适。
- [ ] **Fight Only 两个按钮**（工作区改动）：War Selector 页签 → Fight Only 卡片，原来的一个按钮换成 “Fight on normal map”（普通色）和 “Fight on event map”（红色），没有弹窗；能用事件地图时上方显示红字。606 场全部有事件地图：旧表任务 144 场两种都有、14 场只有事件地图；单人任务副本 9 场两种都有、39 场只有事件地图；副本 301、讨伐 104 只有事件地图。要看：① 两种都有的任务（例：Chasing Shadows、Naadam）分别点两个按钮，落点都站得住，日志 `Scene: Fight Only … map=normal` / `map=event`；② 9 场单人任务副本的事件地图用的是野外锚点的同一坐标（同一套地形），没在游戏里试过；③ Hyperborea 不可用时只剩一个 “Fight Only” 按钮，原地开打（`map=here`）。

- [ ] **玩家攻击在接触时刻结算（工作区改动，`dev/integration`）**：① 近战普攻和技能：敌人掉血、伤害数字、受击动作、火花/顿帧/镜头抖动应在武器碰到的同一刻（按键后 0.38 s），不再是数字先出、火花后到；② 弓/枪/舞者普攻与物理技能：数字、火花、受击和箭插上身体在同一刻（0.6 s + 飞行时间，越远越晚），法系技能仍是 0.38 s；③ 最后一击：现在有火花和镜头抖动，敌人随后倒下（死亡比以前晚 0.38 s 开始）；④ 连按普攻打一个残血敌人：它死后还在路上的那一击不应再跳数字或火花；⑤ 范围技能打一群：各自的数字同时出现；⑥ 挥空（没有目标）只播动作；⑦ 关闭 Combat 页签 → Hit feedback → “Enable hit feedback” 时伤害和技能命中特效也在 0.38 s 出现（以前是按键当帧），只是没有火花/顿帧/抖动；⑧ 0.38 s 是沿用的固定值，若某些职业的动作碰到敌人明显更早或更晚，记下职业和技能（后续可改为读动画时间线）。
- [ ] **出招时招架 + 反击（工作区改动，`dev/integration`）**：① 普攻或技能动作途中按招架：应立刻举盾（以前前 70% 时间按键无效），原来那一击照常命中；看举盾动作打断出招动画后观感是否可接受；② 放技能后、动画结束前成功招架一次敌人攻击：被招架的敌人头上立刻跳一个更大的数字，上方有斜体 “Counter”，同时有火花和顿帧；③ 同一次技能里连续招架第二下：没有第二个反击；④ 普攻途中招架成功：没有反击；⑤ 敌人在远处（弓手/法师）被招架：反击照样命中它；⑥ 范围技能的反击：以被招架的敌人为中心，它身边的敌人也吃到；⑦ 倍率：招架圈缩得快的攻击（快速的怪物攻击、Hard 难度）反击更高，慢的大招更低（×1.5–×4.0）；日志 `Counter: skill … x… (ring … closes/s, … s)`；⑧ 招架挥空后立刻再按：不再没反应，举盾动作放完的那一刻自动再举一次（日志 `Guard: press buffered … opens in …s` → `Guard: buffered press opens the guard.`）；挥空一次的锁定现在是 0.83 s（Normal 原 0.57 s），看是否太长；连挡结束后要等最后一次挡下的动作放完（0.83 s，原 0.35 s）；生效窗口里手滑连按两下会在 0.8 s 后多出一次招架，看是否碍事（碍事就给缓冲加时限）；⑨ “Counter” 字样的大小、位置、清晰度（先定的值：高度为数字的 1/3，倾斜 0.22，略压进数字行顶 12%）。
- [ ] **任务战斗补齐（未提交时为工作区改动，`dev/integration`）**：War Selector 页签 → Fight Only 卡片，第二个下拉 “All battles / Main Scenario / Side Quests / Class & Job Quests / Role Quests / Dungeon / Trial”（任务按纪行分组列出，不再有单独的 Quest 项）。新增 119 场（旧表 73、单人任务副本 46），数据在 `CombatSimulator/QuestBattleCatalog.cs`。要看：① Blood on the Deck（选 Class & Job Quests，搜 “Blood”）：落在船上甲板，敌人 sham shinobi / vanara / Adjunct Ostyrgrein / Gurumi Borlumi，队友 Musosai——阵容模型不支持分阶段，四个敌人同时出场；② 落点：46 场单人任务里 7 场落在同地图的野外区域，39 场直接进副本地图（会显示 “Event map may crash the game.”）；这 39 场里 20 场的落点取自地图上通用的 PopRange，只保证站得住，不保证是剧情里的战斗位置（副本编号 5076 5074 5073 5071 5059 5058 5057 5055 5054 5053 5052 5048 5044 5037 5035 5028 5021 5006 5004 5002）；旧表新增里 6 场进任务专用地图（93 108 150 168 171 175）；日志看 `QuestMap: landing` / `vertical recovery` / `falling`；③ 人形怪是否隐形（demihuman 无身体网格的老问题）；④ 纪行里 Fool Me Twice、And My Axe 现在应能 “Play then fight”（同名纪行条目只有一条带过场时也建立关联）。单人任务副本一律 Fight Only：离线数据判断不出纪行过场在战斗前还是战斗后。
- [ ] **护甲按血量脱落（工作区改动，`feature/gear-drop-tuning`；取代 Dev 页签的 “Hit strip order” / “Hit strip by HP”，已从私有模块移到公开版）** → [GEAR_DROP_LIFECYCLE.md](GEAR_DROP_LIFECYCLE.md) “Activate by HP”：Ragdoll 页签 → **Armor Detachment: Activate by HP** 折叠栏（在 “Armor Detachment” 下面、“Armor Detachment: Allies and Enemies” 上面），三个下拉 “75% HP” / “50% HP” / “25% HP”，各选 None / Head / Body / … / Left ring（默认全 None）。只管玩家自己；不依赖 “Detach armor”（选 Off 也生效）和倒地勾选。规则（`Dev/HitStripLines.cs` + `Dev/ArmorDetachmentByHp.cs` → `KoStripController.SlideOffSlot`）：战斗中血量从线上方掉到线上/线下时，那一行的部位走 Armor Detachment 的物理滑落（上衣/下装不等身体静止，按 “Slide off” 滑下脚外，饰品照常掉）；每条线每场一次；一下穿过几条线时按 75→50→25 逐件掉，间隔 ≥ 0.4 s；回血再掉不会再触发；开战、Reset/Stop、换区、复活重新武装（以当时血量为准，已在线下的线要先回到线上才会再触发）；倒地时没掉完的交给倒地的 Armor Detachment（它跳过已脱且未被换过的槽位）。Reset / Stop 穿回。要看：① 三行各选一件（例：Necklace / Body / Legs），被打到 75%、50%、25% 时依次滑落；② 一下从满血打到 20% 时三件按顺序隔约 0.4 s 掉；③ 上衣/下装是滑下去不是挂着；④ Reset 后全部穿回、再打一遍又会掉；⑤ 选了没穿的部位只记一行 skipped，不影响下一件。日志：`HitStrip: slot Neck at 48% HP (line 50%)`（或 `… skipped: not worn or already off`），随后照常 `KoStrip: preparing slot …` / `committed slot …`。数值先定、可调：0.4 s。
- [ ] **外甲项链自动收起内衣（工作区改动，私有模块，与上一条无关）**：玩家 DrawData 项链槽模型号 = 53（设置 `ArmourNecklaceModelId`）稳定 0.3 s 后，对玩家当前集合里名字含 `Miqo'te Armour (Necklace)` 的已启用 mod（多个取名字里版本最高的，日志 `ArmourSync: using mod …`）设 Penumbra 临时设置 `Under armour = Tucked`（带本插件锁键，以用户自己的永久设置为底，只改这一组），项链不在了就移除临时设置；之后插件自己请求 Penumbra 重绘玩家。切换和重绘都要等安全时刻：玩家身上没有布娃娃、模拟里活着、没有正在准备的脱落、没有从玩家身上生成中/挂着/落下不到 1 s 的部件、不在换区。所以倒地脱落时不切换（尸体上不重绘），Reset 穿回后保持 Tucked、无需再切。换区/登出/卸载时移除临时设置（不重绘）。Dev 页签 → Dev (Experimental) 折叠栏，“Attack Replacement (Experimental)” 下面一行 `Armour necklace sync: active/inactive (mod found/not found)`。日志：`ArmourSync: Under armour = Tucked|Shown (mod '…'); neck 53/…; redrawing the player`。要看：① 戴上项链约 0.3 s 后蝴蝶结消失、角色闪一下（重绘）；② 按血量脱落项链后约 1 s 蝴蝶结回来；③ 重绘时有挂在身上/滑落中的衣物不崩；④ Penumbra 里该 mod 的永久设置始终是 Shown。

### 战争生成器 / 规则（2026-11-13）

- [ ] 地图散开小队、巡逻、哨兵感知开战（`0e35d95`）：远处哨兵贴地是否正确。
- [ ] 春秋救人（`1dd6e23`、`c763b23`）：只有四分之一队友去救、先救主公；复活被打断后进度回落。
- [ ] 战国守尸与夺尸（`7e27feb`、`f3224d8`、`4c4535f`、`244246f`、`71fe043`）：看日志 `War:` 行的抢尸距离/守住者/进度；抢到后 grab 是否真抓起尸体。
- [ ] 人质待戮：玩家待戮时按方向键是否仍播跑步动作；处刑起手 1.5 s、祈祷站位 1.3 m、夺尸 1.5 m / 2 s 是否合适。
- [ ] 两个新战国 profile（`66d23b7`）：Imperial Decisive Battle、Defense of the Imperial Palace 能否正常开局。
- [ ] War Generator 场地卡片：“Despawn all” 位置和列表滚动（`1e41d38`）。

### AI 移动 / 选目标（2026-11-13）

- [ ] 人群是唯一移动方式（`3a08643`）：不再浮空、不走出桥外；看日志 `Crowd:` 行的拒绝数和位置。
- [ ] 队友随战场移动、够得着就打（`6177609`）；看日志 `Allies (…)` 行。
- [ ] 新到场的人落在战斗所在的地面上（`f3224d8`）。
- [ ] 概率选目标（`3891b98`）：换目标频率是否自然，跪地救人/祈祷者是否被集火。

### 战斗与显示（2026-11-13/14）

- [ ] 一套数值（`47f0a69`）+ 队友付 MP（`6e38892`）+ 复活 0 MP（`3ac6147`）：对等难度是否合理。
- [ ] 只剩动作战斗（`94b7f18`）：旧配置载入后无异常。
- [ ] 伤害数字（`a371a6e`、`00f9d20`、`66d23b7`）：自己的数字大小、颜色和位置。
- [ ] 小血条按需显示、按视线显示、找不到敌人时的罗盘（`00f9d20`、`8a8d4ea`）。
- [ ] 结果 banner 标题和原因行（`8a8d4ea`、`66d23b7`）。
- [ ] Camera 页 “Switch to Directed when a battle starts”（`3a90949`）：Start 和战斗中 Reset 时切到 Directed。
- [ ] Effects → VFX → “Others' skill effects” = Limited（`def39cd`）：大战帧数是否改善，自己的特效是否完整。

### 性能（2026-11-13）

- [ ] 20v20 + 多具尸体的帧数（`c74bfc7`、`261450a`、`82e5542`、`3a424ea`、`58fe4dc`）：读日志 `FrameCost:` 行。

### 布娃娃 / 地面 / 水

- [ ] 水面浮力与真实地面（`8f384ce`、`1a1bfbe`、`c40a27d`、`e975f7b`）：Ragdoll 页签 → Ground Detection；台阶边缘、水中漂浮姿态。
- [ ] 布娃娃启动时机 “Ragdoll starts” 各档（`7ea8b86`、`55f3145`）。
- [ ] 凸包拟合在男性鲁加、男性硌狮、拉拉菲尔上是否生效：看日志 `Ragdoll mesh geometry: fitted N/6`。
- [ ] 扭转治理器（`ef0d2d2`、`832d281`）：暴力工况（被踢、拖拽、落地）下脚不反向；看日志 “twist flip unwound” 频率。

### 界面精简（2026-11-09）

- [ ] Professional Mode 四阶段精简（`ca77ee2`、`88a937c`、`5ffc360`、`0a7b2fe`）：Directed camera、Arrows、Formation 的新预设档位还没在游戏里看过。

### 重构（2026-11-14）

- [ ] 武器掉落（A5 搬进库，无录制保护）：死亡时武器脱手、落地、落尸体、远离时消失都正常。
- [ ] A4 后完整版首次加载：布娃娃激活/停用、热重载（库 DLL 随插件重载）、旧配置读入无异常；之后重跑读 `bin/Release` 的 RagdollHullFit、RenderedGeometry。
- [ ] 武器回收（私有模块，A3b 改走扩展接口，私有仓库 `591b9c4`）：完整版里照常工作；55 份金标准是公开版录的，覆盖不到这条路径。
- [ ] 3 版录制器（A2b `c8526f7`）第一次在游戏里跑：网格碰撞、头发、武器落尸体、网格体积的录制能回放（网格体积只核对输入）。

### 2026-11-15 批次

- [ ] 库 0.1.0-beta.3（A6 拆分，插件 `090f549`）：布娃娃、头发、软组织、抓取、尸体穿行、武器、肢解照常。
- [ ] 过场跟拍镜头（Camera → Cutscene Shots）：Play Now 画面切进机位；日志 `CutShot: camera check` 误差小、`pose handed … in N` N>0；FoV 是否对；近景角色不淡出。
- [ ] 敌人行为层：多对多开巡逻时全员巡逻（日志 `patrolling`，不再 `idle 100%`）；Enemy Control 只在战败后接管；1v1 战败立刻接管；被救起不接管。
- [ ] 可达生成：不再刷到墙外/崖上/地下；日志 `spawn spot moved`、`post moved`。
- [ ] Enemy Control 精简（只控制一个敌人）：Effects → Enemy Control → Show Enemy Control GUI 打开的窗口里不再有 Swarm 折叠栏；控制、镜头切换、Release、抓取照常。（手臂姿势部分已被 2026-11-21 的恢复取代，见下一节。）
- [ ] Fighting Mode 删除：旧配置载入无异常；Combat 页签没有 Fighting Mode 折叠栏，快捷栏没有 Fighting Mode 勾选；Enemy Control 照常（它从 FightingModule 移到 ActorsModule）。
- [ ] 服务器安全修复（2026-11-15）：Diagnose → Client-Side Safety 有三行（UseAction / UseActionLocation / Hard-target guard）；战斗中按住技能后开战，排队的技能不发到服务器（排队技能多半重走 UseAction；直接调 UseActionLocation 的是地面目标确认和 BossMod 这类插件，日志 `Suppressed direct UseActionLocation`）；停战后 Spawn 留下的敌人点不中（GPose 里也点不中）（日志 `FakeActorGuard: simulated actors not targetable`）；原生血条/目标栏战斗中隐藏、停战恢复，位置不变；坐骑上/坐下时 Recover Player Animation 拒绝并提示。
- [ ] 玩家冻结恢复（2026-11-15）：战败后 Enemy Control 用 WASD 控制敌人时，玩家本人原地不动；复活/重置/停战后能正常走动。
- [ ] 精确抓取点（2026-11-15，库 0.1.0-beta.4）→ [ENEMY_CONTROL_GRAB.md](ENEMY_CONTROL_GRAB.md) §3：Enemy Control 窗口抓取对两端的 Pick 能点中模型（日志 `GrabAnchor: picked …` 的 ray residual 在几像素内、round trip ≈ 0），点击不落到游戏选目标/镜头，Esc 取消；标记画在点上；抓取时两点贴合（`GrabAnchor: pair N after 1.0 s — gap` 小）；缩放 ≠ 1 的生物看 `scaled vs unscaled` 差值并确认点落在可见的手上；换种族/脱衣后玩家点 `re-snapped` 幅度合理；点在前臂等非手骨上时手指不乱弯；没设点的对与以前一样。
- [ ] 库 0.1.0-beta.4：布娃娃、抓取照常（回放 97/97、扩展 6/6 已过）。

### 2026-11-21 批次

- [ ] 手臂姿势覆盖恢复 → [ENEMY_CONTROL_GRAB.md](ENEMY_CONTROL_GRAB.md) §2 第 9 条：Effects → Enemy Control → Show Enemy Control GUI 打开的 “Enemy Control” 窗口里，Grab pairs 下面有 Enable arm pose override，勾选后 Fitting 下面出现 Left Arm Pose / Right Arm Pose 折叠栏（Upper arm / Forearm 的 X/Y/Z 滑条、Reset）；抓取时敌人手臂按滑条转、放开约 1 s 后随抓取动画一起恢复；不抓取时不生效；Grab Profiles 保存再载入后手臂角度和精确点都在；带精确点的对与手臂覆盖同时用时，敌人端点跟着转过的手臂走。
- [ ] Armor Detachment 删除 “Still-attached pieces follow the body”：Ragdoll 页签 → Armor Detachment 折叠栏里没有这一项；脱落、半脱挂、Detach Now 照常；尸体被抓起时还穿着的衣物与之前（选项关）一样。

### 2026-11-22 批次

- [ ] **寒冷地区呼气白雾**（无界面选项）：加载时日志 `ColdBreath: hook installed at 0x… (module offset 0x8CF2E0)`（找不到时是一条 `ColdBreath: … not found … (feature off)` 警告）；Diagnose 的 “Functions we hook” 表里有 `ColdBreathSuppressor.Detour`。到有白雾的寒冷地区（例：库尔札斯中央高地 / 西部高地）开战：玩家、敌人、队友死后白雾停（每具身体第一次被跳过时一行 `ColdBreath: suppressed on <名字> (simulated death)`），活着的人照常呼气；复活 / 重置 / 停战后又开始呼气；`FrameCost:` 无变化。
- [ ] Detach armor 三档时机；On KO 倒地当下脱（Body/Legs 选 “Drop when the body settles” 时上衣裤子仍等身体静止）；On ragdoll activated 等物理开始。
- [ ] 分离 Timing：On death 时部件当下飞出、身上部位同时消失，布娃娃启动时不重现不闪；敌人不再有部件已飞出而身上仍在的约 3 s。
- [ ] 用 Glamourer 换种族和装备后，分离部件与护甲克隆是当前外观（含 Penumbra 模组）；日志无 `skeleton did not match` / `never resolved`。
- [ ] 液体效果：Reset 后日志不再连续出现 “World fluid layer”；离倒地点 10–20 m 转镜头不掉帧；再次出现时不卡。
- [ ] Directed 死亡构图恢复：Camera mode = Directed 时倒地是原来的构图（落到尸体旁、带凶手），Directed Camera 折叠栏里有 Directs / Body coverage / Death shot（Looking up / Default / Looking down）/ Show toolbar，“Dynamic Cam” 工具条可开；日志有 `DynamicCam: death framing armed`、没有 `DeathShot:`；过场死亡镜头结束后 `DynamicCam: death framing resumes after the cutscene shot`。用户保存的六个值若在此前被清掉，由协调者从备份恢复（缺失时的默认值：`DynCamDeathIgnoreKiller` false、`DynCamDeathBodyVisibility` 1.0、`DynCamDeathBodyBand` −0.45、`DynCamDeathAngle` 0.45、`ShowDynamicCamToolbar` false、`DynCamDebugOverlay` false）。
- [ ] **死亡镜头：被抓机位 + 五个新档案**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §4、§6.1：被抓起时远近与改动前一样（约 1.5 m），头顶靠近画面上沿、上方只留一点空间，画面往下到髋和大腿中部之间；Level / Slightly above 都看。Duel death shot 下拉逐个看 Level close、High close、High full body、Ground line close、Ground line full body：Ground line 两个在倒下、布娃娃落地、左右拖动时身体下沿一直贴着画面底边（落地时缓动，不跳），上方是周围环境。
- [ ] **死亡镜头记住的角度**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.1、§11 第 0 条：死后把镜头转到一侧 → 重置（日志 `DeathShot: remembered +N° from the facing at death (simulation reset; …)`）→ 下次死亡镜头平滑转到同一侧（`remembered angle … easing …`），画面与上次相同；转的过程中拖动即停、跟手；没转过相机的死亡不改记住的值；折叠栏最下面 **Forget angle** 按钮按后下次留在原位；重启游戏后仍记得。
- [ ] **自动死亡镜头，水平方向归玩家**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §11：倒下时镜头不绕，留在原方位，只降低、靠近、对准身体；左右拖动（鼠标 / 右摇杆）绕身体转、跟手，松手即停，之后布娃娃开始 / 静止都不自己转（5 s 汇总 `player's orbit +N° since the start`，不动手时不变——若在变说明游戏自己动了 yaw）；上下拖动无反应；Duel death shot 三个档案（Low close / Low on the face / Low full body），死亡中换档案只缓动仰角和距离；转到墙后时沿原方向收近（`view blocked … pulled in front of it`）、转开后缓回；被抓起时画面从头顶到大腿中部、头顶上方不空（When grabbed：Level / Slightly above），左右仍归玩家；保存的旧档案值迁移后下拉显示正确。
- [ ] （被上一条取代，不用看）自动死亡镜头，上一版的一族档案（只在 Duel 模式）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §11：Camera mode = Duel → Duel Camera → Duel death shot 逐个档案看；全程没有硬切（日志 `side at … (eased over N°)`）；Auto 在身体静止时多数不动；被抓起时缓到上半身（When grabbed：Level / Slightly above）、晃动时画面稳、放下静止后缓回；Allow below ground；`camera check`；`rays/frame`。
- [ ] （已删除，不用看）Side preference（Camera 页签 → Duel Camera 折叠栏）：Face side 时镜头在脸朝向的一侧（日志 `DeathShot: side at … preference face side: met (face azimuth N°)`）；若明显在后脑勺一侧，说明游戏里读到的头骨旋转与录像不一致；脸朝天时与 Nearest 相同；其余三个选项各看一次；死亡中改偏好相机缓过去。
- [ ] Allow below ground（Camera 页签 → Duel Camera 折叠栏里的勾选，默认关）：勾上后躺地的低机位到地面以下仰拍，地面从下面看不见（5 s 汇总里 `eye … m BELOW ground`）；游戏没有把相机推回地面以上；水边、室内时的画面；墙边沿原方向收近（不换侧）；关掉或被抓起时相机穿过地面升上来、不跳。
- [ ] 旧配置载入无异常（`DeathShotProfile` / `DeathShotBelowGround` 迁移到 `DuelDeathShot*`）；战斗时的 Directed 构图（越肩、敌人入画、缩放 / 俯仰记忆、复活后回到战斗构图）照常。
- [ ] 决斗镜头（已接入，未在游戏里看过）→ [DUEL_CAMERA.md](DUEL_CAMERA.md) §10：Camera 页签 → Camera mode = Duel，折叠栏 Duel Camera（状态行 + Framing）。看：日志 `DuelCam: camera check over 60 frames`（眼位 / 注视点差毫米级、镜头差 < 1°）；**移动手感**（日志 `start` 行的 movement mode；Legacy：W 朝对手、A / D 绕对手转；Standard：A / D 原地转身、Q / E 绕圈；不按鼠标键时镜头不漂到玩家正面；屏幕正上方与 W 差约 20° 别不别扭）；没有敌人约 2 s 后镜头回到游戏相机；两人分居画面两侧、近紧远宽；穿过对手后镜头不越线、约 1 s 转回；推近（重击 / 格挡 / 大招 / 击倒）的幅度和频率；多敌人时换对手不乱跳；左右拖动回正、俯仰方向对不对、滚轮；墙边 / 背靠墙 / 坡地；倒下时死亡镜头无跳接手、过场镜头后 `DuelCam: resumes`；Follow bone 与 Directed 不变。
- [ ] 死亡引导（库 0.1.0-beta.5，未在游戏里看过）→ [RAGDOLL_DEATH_GUIDANCE.md](RAGDOLL_DEATH_GUIDANCE.md) §6：Ragdoll 页签 → Ragdoll Trigger → **Death guidance**。旧配置载入后是 Limp、行为与以前一样，Ragdoll 页签不再有 “Guided Collapse” 折叠栏。选 Hold the legs：日志每具身体一行 `Ragdoll: guidance HoldLegs -> HoldLegs (start Lying, …): N joint(s) held, M body(ies) held to the ground`；躺下的尸体腿型保住、不再慢慢滚成俯 / 仰、不比 Limp 抖；跪 / 蹲结束的死亡动画小腿留在原地，但前折和抖是否难看（离线不过门槛）；踩 / 打 / 踢后 0.3 s 松开、抓起立刻松开；很久以后没有“第二次塌下去”。Auto：日志里每具身体选了哪一档。Knee buckle：延迟 0 时与以前的 “Knee buckle on death” 一样，延迟 3.7 s 时日志是 `-> None`。敌人、队友尸体同样生效，`FrameCost:` 无明显变化。
- [ ] 库 0.1.0-beta.5：Limp 下布娃娃、抓取、头发、武器照常（回放三模式 97/97、扩展 6/6 已过）。

### 2026-12-09 批次

- [ ] **人类敌人用自己武器的战斗站姿**（分支 `feat/enemy-weapons`）：玩家先换成与敌人武器不同的职业（例：赤魔），用 War Generator 页签 → “2. Spawn it” 生成一个人类模型 NPC（空手的会拿隐形拳套，按格斗家/武僧站）。看它待机/战斗站姿是不是它自己武器的，而不是玩家的。开发版日志每个人类角色一行 `SpawnWeapon: '<名字>' first draw MH=…/…/… (timeline N) OH=… | final MH=… (timeline N) OH=… | ClassJob=… | same weapon at first draw`：first draw 与 final 的武器应相同；如果写着 `DIFFERENT` 或出现 `its weapon was gone from the draw data at the draw` 警告，说明绘制前写入没留住。若武器对了站姿仍是玩家的，说明站姿另有来源（届时再考虑生成后重绘，注意 §3“崩溃分析”里的重绘竞态）。另看：武器照常显示（不隐形、不重复）、生成不崩。
- [ ] **Weapon override**：War Generator 页签 → “2. Spawn it” → Weapon override 选一个类型（例：Archer's Arm），生成人类模型 NPC：拿最弱的弓（Weathered Shortbow）、按吟游诗人站姿、放弓的技能、远程射箭有箭；死后弓掉落。选 Gladiator's Arm 时左手有盾。原本就有武器的 NPC 也被换掉。日志 `NPC '<名字>': weapon override '<类型>' -> item … MH=… OH=…`。亚人、怪物、野外选中的 NPC 不变；选回 Off 后空手 NPC 仍是拳套。清单见 `dotnet run --project Tests/WeaponOverride -c Release`。

### 2026-12-08 批次

- [ ] **生成的怪物和野外真怪一样大**（分支 `fix/spawn-scale`）：先关掉 Effects 页签 → NPC Scale，在有同种真怪的地方用战争生成器 / Virtual Enemies 生成它（例：奥尔特罗斯 BNpcBase 3367，Scale 1.7）。开发版日志每生成一个 NPC 约 1.5 s 后有一行 `SpawnScale: '<名字>' base=… model=… go.Scale=… draw.Scale=… cb+2A0=… cb+2A4=… skel=… hitbox=… charData.ModelScale=… bnpcBase.Scale=… | real(sameModel) '<真怪>' … spawn/real=1 MATCH | npcScaleEffect=off`。修好的样子：生成怪 `go.Scale = draw.Scale = bnpcBase.Scale`、`cb+2A4` 与同模型真怪相同（怪物应为 1）、`skel` 与真怪相同、结尾 `MATCH`；旧版预计是 `cb+2A4=1.7`、`skel≈2.89`。附近没有同模型真怪时写 `real(otherModel)`，只能对照字段。人形 BNpc（Type 1/2）也看一眼：`cb+2A4` 由游戏按种族身高算，应与真怪一致。打击距离、碰撞、布娃娃大小随画出的大小走，不应再显得“隔空打”。

### 2026-12-06 批次

- [ ] **肘是松的**（库 0.1.0-beta.8 本地包，nupkg SHA-256 `5336e3ce…`，DLL `705fdfbd…`，未发布）→ [RAGDOLL_JOINT_MODEL.md](RAGDOLL_JOINT_MODEL.md) §2、§3：Enemy Control 抓起尸体（抓头）走动 / 转身时，前臂相对上臂会甩动，不再是一根直棍；静止提着时手臂自然垂直下垂（这是对的，不算僵）；躺在地上的尸体肘保持倒下时的弯曲（被地面托着，不是锁死——一抓起来就会动）；躺着 / 下落中启动布娃娃时手臂不被甩开（`0e2340a` 的效果保持，离线看开头踢动更小）；膝盖表现与之前一致；布娃娃静止下来可能比之前慢一点（离线：8 s 内静止 53/49/47 → 38/37/41，共 97）。
- 肘轴改取弯曲平面（beta.8 新包）：抓取前臂旋前的尸体，前臂应能甩动并伸直；交接第一帧手臂不得跳动；
  站立、倒地姿势的肘部观感不应变化。

### 2026-12-05 批次

- [ ] **肘不再僵住**（库 0.1.0-beta.8 本地包，未发布）→ [RAGDOLL_JOINT_MODEL.md](RAGDOLL_JOINT_MODEL.md) §2：Enemy Control 抓起一具死时手臂弯着的尸体，肘应垂直伸开而不是停在死时的角度；躺着 / 下落中启动布娃娃时手臂仍不被甩开（`0e2340a` 的效果保持）；站着启动（战斗架势，左臂）手臂不抽动。（被 2026-12-06 批次的“肘是松的”取代）

### 2026-11-29 批次

- [ ] **角色网格碰撞**（库 0.1.0-beta.6，未在游戏里看过）→ [MESH_COLLIDERS.md](MESH_COLLIDERS.md) §3、§4：Ragdoll 页签 → Mounts & NPCs → **Exact character & mount collision**（“Enable NPC Collision” 关时变灰；默认关；下拉 “Collision shape” 已删）。勾上后骑乘死亡：骑上坐骑时日志 `MeshColliders: captured 0x…: N bone regions …`（预热）；死亡时 `MeshColliders: extra actor pieces=N tris=… build=… ms, posed by its ragdoll`；骑手趴在 / 坐在坐骑身上，不穿过、不弹飞，坐骑倒下时跟着下去；`MountCollision:` 行 `exactCharacterCollision=on`；`FrameCost:` 的 mesh pieces 毫秒数；敌人 / 队友模型读不出时日志 `bone capsules for it`。关时一切与以前一样。
- [ ] **换区不崩**（分支 `fix/territory-change-crashes`，移植 RagdollSystem `37424b7`/`5c3d9dc`/`c9e0037`②；共用判断 `Core/AreaChange.cs`）：布娃娃中（玩家死后倒地）且 Ragdoll 页签 → Armor Detachment 有护甲脱落 / 半脱挂件在场时，传送、返回（Return）、退出副本都不崩；几秒后（过去的崩溃落在换区后 2–4 s）也不崩。日志：换区时出现 `Ragdoll: area change — separated parts and armour pieces paused` / `ragdoll steps paused` / `clone teardown deferred to a safe frame` / `character writes skipped`（各至多每 5 s 一行），换区结束后一行 `Ragdoll: area change over — N deferred clone(s) deleted, M already gone with the area`。另看：换区后玩家动画正常（不卡在定格——换区中跳过了恢复动画速度）；新区里没有残留的脱落装备；平时（不换区）脱落、分离、武器掉落、尸体布娃娃与以前一样。

### 2026-12-06 批次

- [ ] **死亡过渡 Follow**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera → **Death transition** 选 Follow）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.2、§11 第 10 条：下拉只有 Default / Follow，以前选过 Focused / Delayed 的显示并按 Default 工作；快速倒下、被击飞时镜头和身体一起走、身体不先滑到画面边上；取景远近与 Default 相同；静止后画面与 Default 一样；无跳、抽动的尸体画面不抖；斜坡上身体朝相机倒时眼位是否往坡上退得难看。日志 `DuelCam: transition=Follow …` 每秒一行 `look-at M m off the shot's subject`（约 0.1 m），静止行 `trailed the shot by M m on average`，可与 Default 的静止行对照。
- [ ] （被本批“Low-mid 对调”一条取代，不用看）**死亡镜头 Low-mid close / Low-mid full body**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera → **Duel death shot**，在 Low full body 和 Mid close 之间）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §4、§11 第 11 条：高度是否落在 Low 和 Mid 之间、偏 Low。躺地的尸体：Low-mid close 眼位不再贴地（5 s 汇总 `eye … m above ground` 约 0.25–0.35 m，Low close 约 0.16 m），略俯；Low-mid full body 约 0.4–0.6 m，明显没有 Mid full body 那么俯视。站 / 跪时 Low-mid close 略仰、Low-mid full body 近乎平视。Allow below ground 开着时它们不进地下。原有档案应与以前完全相同。
- [ ] **死亡过渡 Zoom**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera → **Death transition** 选 Zoom）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.3、§11 第 12 条：镜头位置和走法与 Default 一样，只有焦距在变——身体远 / 小时拉近（最窄 15°），头顶或膝盖要出画时放宽（最多比档案自己的宽 35%）；不跳、不抖、变焦不快于 15°/s；静止后保持变焦后的取景，档案自己的慢推近照常。用户的设置（Duel death shot = Ground line close）：从远处倒下时先拉近，静止后多半比 Default 略宽（约 40°），头顶和两膝都在画面里（离线 55.9% → 90.2%）；身体贴在画面底边时以视轴为中心的变焦拉不近，看这是否显得“该拉近却没拉近”。日志 `DuelCam: transition=Zoom — … Now: lens A° → target B° …, head top to knees N% of the frame's height`，身体在动时每秒一行（含 `lens X–Y° in the last second`），静止一行；5 s 汇总 `lens … (zoomed; the shot's own …°)`。已存的 Default / Follow 不受影响。
- [ ] **死亡过渡 Zoom follow**（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera → **Death transition** 选 Zoom follow）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.4、§11 第 13 条：镜头位置和走法与 Follow 一样（倒下、被击飞时镜头和身体一起走，没有 Zoom / Default 那约 0.5 s 的滞后），焦距照 Zoom 变（拉近 / 放宽、最窄 15°、≤ 15°/s）；静止后与 Zoom 的画面相同。看：倒下时是否还觉得“有延迟”；Ground line close 上原地瘫倒、躺下后镜头还在往近处收的一两秒，头顶或膝盖会不会短暂出画（离线合成约 0.8 s；变焦平滑参数与 Zoom 相同，放宽更快会更抖，§5.4 有数据）。离线（录像，八个档案合计）：三点在画面里 Zoom 80.1% → Zoom follow 82.0%，注视点落后 0.164 → 0.051 m，镜头角加速度 p99 68 → 61°/s²。日志 `DuelCam: transition=Zoom follow — … exactly as Follow (…), only the lens changes: …`，身体在动时每秒一行（Zoom 的数后接 `look-at M m off the shot's subject …; carried C m with the body`），静止一行；5 s 汇总 `lens … (zoomed; the shot's own …°)`。已存的 Default / Follow / Zoom 不受影响（存的数字 6）。
- [ ] **死亡时停 BGM**（分支 `feat/death-bgm-mute`，未在游戏里看过；离线 `Tests/DeathMusic` 27 项已过）：Effects 页签 → **Sound** 折叠栏 → “Stop music while you are down”（默认关）。勾上后模拟战斗中倒下：BGM 立刻无声，日志 `DeathMusic: player down — BGM muted (it was on, IsSndBgm=0).`；Revive / Reset / 新开一场 / Stop 后音乐回来，日志 `DeathMusic: player back up … — BGM restored` 或 `simulation stopped …`。要核对：①写 `IsSndBgm` 后游戏是否当场静音、当场恢复（不用重开设置窗口）；② 系统设置 → 声音里 BGM 的“静音”框跟着勾上 / 取消；③ 倒下前自己已静音 BGM：日志 `already muted … left alone`，复活后仍静音；④ 倒下期间自己在系统设置里把 BGM 打开：日志 `unmuted by the user`，这次倒地不再被静音；⑤ 倒下时换区、关掉勾选、热重载插件，音乐都回来（`zone change` / `option turned off` / `plugin unloaded`）；⑥ 游戏原生死亡不受影响。
- [ ] **死亡镜头 Low-mid 对调 + 新 Low-mid full body + 删除 Low on the face**（用户：Zoom follow 下的 Low-mid full body 很喜欢，但不是全身镜头；Low on the face 不要了）（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera → **Duel death shot**）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §4（2026-12-06 晚）、§11 第 11 条：**Low-mid close（存的数字 24）现在就是原来的 Low-mid full body**，数值逐个相同（离线 Default / Follow / Zoom / Zoom follow 各 1552 次逐位相同），躺地约 1.9 m、眼位离地约 0.4–0.6 m，配 Zoom follow 转到脚那一侧镜头收到 15–20°——应与用户喜欢的那个画面完全一样；原来的 Low-mid close（髋到胸、仰 8°）删除。**Low-mid full body（25）是新的**：同样高度（俯 2°、眼位下限 0.38 m）、安全框 0.85 → 0.55，躺地约 2.7 m（×1.4），身体四周留出空间；配 Zoom / Zoom follow 时框头顶到脚（框进 0.55，变焦不吃掉留白；日志 `head top to feet`），转到哪一侧都是全身、镜头约 27–33°，静止时两脚 100% 在画面里。**已存了 25 的用户现在得到的是新的全身镜头**；想要原来那个画面要改选 Low-mid close。Low on the face 删除：存的 10（以及原来迁到它的 11）读成 Low close，下拉显示 Low close。其余八个档案逐位不变（四种过渡各 12416 / 12416）。看：Low-mid close 是否仍是那个画面；Low-mid full body 够不够远、留白合不合适（0.55 是先定的，0.62 ≈ 2.4 m、0.50 ≈ 2.9 m 可换）、站着时约 5 m 是否太远。
- [ ] **死亡镜头：四个 close 档改为 Low-mid close 的做法，四个 full body 档变焦到脚**（用户：Low-mid close 的做法用到其他 close 档上）（Camera 页签 → Camera mode = Duel → 折叠栏 Duel Camera → **Duel death shot**，配 **Death transition** = Zoom follow）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §4（2026-12-06 夜）：Low close、Mid close、High close、Ground line close 改为全身贴合的距离（躺地约 1.9 m）+ 各自原来的高度，Zoom / Zoom follow 下框头顶到膝盖，转到脚那一侧应变成 15–20° 的长焦近景（与 Low-mid close 一样，只是高度不同）；Low / Mid / High / Ground line full body 在 Zoom / Zoom follow 下框头顶到脚、始终是全身。Default / Follow 下四个 close 档也变远了（全身主体），这是接受的变化。24、25 不变。没有离线对照表（用户要求跳过）。看：每个 close 档在脚那一侧是否都有那种长焦近景；Low close 贴地（没加眼位下限）时画面是否还好；full body 档在 Zoom 下是否离得合适（安全框 0.85，没留额外空间）。
- [ ] **死亡镜头：close 档在 Zoom / Zoom follow 下转向头顶到膝盖**（用户：close 档只有从头 / 脚那一端看才拉得近，侧面看和 full body 一样；头顶到膝盖必须真的框满，任何角度；分支 `fix/close-shot-aim`）（Camera 页签 → Camera mode = Duel → 折叠栏 **Duel Camera** → **Duel death shot** 选 Low close / Low-mid close / Mid close / High close / Ground line close，**Death transition** 选 Zoom 或 Zoom follow）→ [DEATH_SHOTS.md](DEATH_SHOTS.md) §5.3 “close 档转向”：眼位不变，视线从眼位转到头顶—膝盖这一段上、镜头按这一段贴合，侧面看应明显拉近（离线侧面约 31–33° → 22–23°，头顶和膝盖都到画面边缘 0.92；Ground line close 约 36° → 21°，地面线仍贴在画面底边附近、头顶不出画）。看：倒下和左右环绕时视线的转动是否顺（≤ 15°/s，和变焦同一套平滑）、会不会觉得“镜头自己在摇”；从脚那一端看 15° 下限仍收不紧（转向前也一样）；墙边时若视线会穿墙，应转回原来的视线（日志 `turning back: a wall stands in that view`）；Low-mid close 从脚那一侧的长焦近景是否还在。日志 Zoom 状态行带 `view turned N° onto the span (look-at moved M m)`，退到大腿中部时 `to mid-thigh`（应极少）。全身档、Default / Follow 逐位不变。

### 2026-12-06 批次

- [ ] 开打即在射程内就原地出手（`CombatantMath.InReachOnEngage`、`SimulatedNpc.ReachTarget`）：War Generator 把敌人刷在约 1.2 yalm 处开战，近战敌人不再先往里挪到站位间隙再打，站着就打；远程/法系敌人开战时目标已在射程内同样原地开火。换目标时同理（新目标已在射程内就不走）。目标跑出射程后照旧追击、停在站位间隙。开 Enhanced enemy tactics 时：近战名额（Melee attackers at once）未满则贴身的新敌人当帧拿到名额、原地打；名额已满仍去外圈等位（上限不变）。只改敌人，队友不变。

### 2026-12-07 批次

- [ ] **衣物撕裂成几块（Break apart）**（分支 `feat/garment-break-apart`，用户批准“方案 1”）→ [GARMENT_BREAK_APART.md](GARMENT_BREAK_APART.md)：Ragdoll 页签 → **Armor Detachment** 折叠栏 → **Removed pieces** 选第三项 **Break apart**（默认仍是 Fall physically；设置 `KoStripBreakApart`，已保存的设置不动）。勾 Body / Legs，点 **Detach Now** 或倒地：上衣分成躯干、左右袖子、（有的话）下摆/燕尾，下装分成腰、左右腿、（有的话）裙摆，每块一个辅助角色，按骨骼分界，接缝处跨边界的三角形会被压扁（离线：各块自身顶点 p95 位移 34 mm，旧的“整段收到子树根”做法 144 mm）。要看：① 脱落前整件看起来完整、没有缝、没有闪；② 身体静止后各块分别滑落并散开（袖子/腿往各自一侧，下摆/裙摆往后），不叠成一堆；③ 接缝处（肩、腰、胯）有没有难看的拉丝或尖刺；④ 下摆/裙摆那一块（一个髋部刚体 + 垂下的链）落地是否自然；⑤ 半脱挂（现在总是这样）时只有躯干/腰那块按勾选挂在身上（Waist/Belly/Chest/Collar，肩头算 Upper arm），袖子、腿、下摆、裙摆一律撕下掉落；⑥ Dropped pieces 选 Fade 时每一块都淡出；Reset、传送/换区后没有残留的块，换区不崩；⑦ Allies / Enemies 勾上时敌人也撕裂，打多个敌人后（每人上限 16 块，不为撕裂挤掉旧块）后来的衣物整件掉落；⑧ 帧数（每人最多多 7 个辅助角色）；⑨ Penumbra 模组衣物也能撕裂（读不到模型时整件掉，日志一行）。日志：`KoStrip: slot 4 breaks apart on 0x… — 4 region(s) (torso, left sleeve, right sleeve, tail), 4 helper clone(s), setup N ms`（slot 4 上衣、7 下装）；预算不够 `KoStrip: slot … drops whole — breaking it needs N helper clones, room for M (…)`；每块 `GearDrop: clone idx=… armed (slot=1, bone=j_ude_a_l, region=left sleeve, hanging=False)`；读不到模型 `GearDrop: break apart — model of slot … could not be read (…); it drops whole`。先定的数值（可调）：侧块至少占 3% 顶点且 70% 顶点 ≥90% 权重在块内才单独成块、左右成对决定；散开速度 0.9 m/s + 上抬 0.45 m/s；玩家预算 16 个辅助角色。
- [ ] **Half off 勾选表加“Tick all / Untick all”**：Ragdoll 页签 → Armor Detachment，勾了 Body 或 Legs 时，“Top stays on at” 表上方一行两个按钮；Tick all 把上衣 8 项和下装 5 项全勾上，Untick all 全部取消，两张表同时变，立刻保存。
- [ ] **删除 “Body / Legs” 下拉，一律半脱挂**（用户裁决）→ [REAL_ATTACHMENT.md](REAL_ATTACHMENT.md)：Ragdoll 页签 → Armor Detachment 里没有 “Body / Legs” 了；勾 Body 时直接显示 Tick all / Untick all、“Top stays on at” 表，勾 Legs 时显示 “Trousers / skirt stay on at” 表，再下面是 Pull（Body、Legs 都不勾时这一块不显示；Removed pieces = Just vanish 时变灰）。要看：① 勾了部位：和以前 Half off 一样，等身体静止后挂在身上；② **Untick all**（或某一张表什么都不勾）：脱下当时立刻整件滑落（按 Pull 往脚的方向拉），不再等身体静止，也不再有以前“先在身上慢慢往下滑再掉”的效果；③ 以前选 “Drop when the body settles” 的配置：升级后两张表全是空的（= 滑落）；以前选 Half off 的勾选不变；④ Break apart：两张表全空时每一块都撕下掉落，躯干/腰也不挂；袖子、腿等撕下的块现在脱下当时就掉，不再等身体静止。日志照旧：`GearDrop: clone idx=… armed (…, region=…, hanging=True/False)`。
- [ ] **Break apart：上衣躯干再沿脊柱分成胸、腹两块**（用户要求试做；没有新选项，属于 Break apart）→ [GARMENT_BREAK_APART.md](GARMENT_BREAK_APART.md) “Where the torso splits”：分界骨 `j_sebo_b`（离线比较 `j_sebo_a` / `j_sebo_b` / `j_sebo_c` 后选定：分到的上衣最多，接缝 p95/p99 最低）；胸块 = `j_sebo_b` 以上（胸、领、颈、肩头），腹块 = `j_sebo_a`、`j_kosi`；两块都要过同样的 3%/70% 门槛，不过就保持一整块躯干。240 件样本里 120 件上衣有 49 件分出胸块（从不与下摆同时出现），原来整件掉的 10 件里 9 件现在分成胸+腹。代价：这些上衣的躯干顶点 p95 3.5 → 32.2 mm、p99 28.0 → 59.5 mm、边长变化 >25% 的三角形 2.2% → 8.8%（胸腹之间多了一条横向接缝，大多是混合权重）。挂身：Collar、Chest、Upper arm（肩头）挂胸块，Belly、Waist 挂腹块；各自没勾就和袖子一样撕下掉落（立刻滑落）；袖子不单独成块时跟胸块走。预算：上衣最多 5 个辅助角色（腹、胸、双袖、下摆），全脱最多 14，玩家上限 16 不变。Ragdoll 页签 → Armor Detachment → Removed pieces = **Break apart**，勾 Body，点 Detach Now：要看 ① 胸腹接缝（大约在胸下 / 腰上）的拉丝、压扁有多显眼；② 只勾 Waist 时腹块挂着、胸块连同肩头掉下；只勾 Collar 时反过来；③ 帧数。日志：`KoStrip: slot 4 breaks apart … (torso, chest, left sleeve, right sleeve) …`（torso 此时就是腹块），每块 `GearDrop: clone idx=… armed (slot=1, bone=j_sebo_b, region=chest, hanging=True/False)`。
- [ ] **留在身上的部分按穿着时的样子画，不再穿模**（2026-12-08，用户报告挂着的部分已经穿进身体）→ [REAL_ATTACHMENT.md](REAL_ATTACHMENT.md)：被勾住的段落之下的所有骨骼（胸、模组软组织骨、领口/脊柱辅助骨、腰被勾住时的裙摆骨，以及挂在这些骨上的额外骨架）每帧直接复制身体的实时姿势（`MirrorPinnedSegments`，在所有写姿势的步骤之后运行，Break apart 的区域隐藏随后重新施加）；没勾住的部分不变。Ragdoll 页签 → Armor Detachment，勾 Body / Legs 并勾若干部位（例如 Waist、Collar），点 Detach Now 或倒地：要看 ① 留在身上的部分与身体贴合，跟着布娃娃和胸部/软组织晃动，不穿模；② 留下与被拉下部分之间的接缝不断开、不跳（身体快速移动时可能有一帧的差）；③ Break apart 时挂着的躯干/胸/腰同样贴合，撕下的块不受影响。日志：每件开始挂时一行 `GearDrop: clone idx=… slot=1 [region] hangs on the body: N bone(s) mirrored from the body's live pose (pinned segments: …)`（每秒的 mirror check 诊断已删，见下一条）。
- [ ] **“Held parts follow the body exactly” 改为勾选项，默认关**（2026-12-08，用户裁决）：Ragdoll 页签 → Armor Detachment，勾 Body 或 Legs 时在勾选表和 Pull 下面；关 = 加照搬之前的行为（只有被勾住的物理段跟着身体），开 = 上一条的照搬。每秒一行的 `mirror check` 诊断已删除；开着时每件开始挂时仍有一行 `… hangs on the body: N bone(s) mirrored …`。照搬不再包括武器/挂件挂点骨（`n_buki_*`），Break apart 的块只照搬自己区域的骨（00:33 那次 `mirror check` 的大数字来自 `n_buki_l` 和区域外被随后隐藏的 `iv_*` 腿部骨，不说明身体本身的偏差）。要看：默认关时与加照搬之前一样；勾上后挂着的部分是否更贴身。
- [ ] **Break apart：挂在身上的块之间不再有往身体里收的接缝**（2026-12-08，用户批准）→ [GARMENT_BREAK_APART.md](GARMENT_BREAK_APART.md) “Seams on pieces that stay on the body”：胸块和腹块都会挂在身上时（例如勾了 Waist 和 Collar），不再拆开，画成一整块躯干（少一个辅助角色）；日志 `GearDrop: break apart — chest and belly both stay on the body; drawn as one torso piece`。离线：挂着的块的边界顶点里有 24% 来自胸腹接缝，合并后这些不再往身体里收；剩下与撕下的块（袖子、腿、下摆）之间的接缝仍按接缝关节收缩（边界顶点往身体轴线内收 p95 32 mm，>10 mm 的占 28%）。试过的其他收缩方式（沿骨方向压扁、部分缩放、各收在自己关节）都会在挂着的块上留下撕下部分的残影（6–50% 面积），没有采用。要看：Ragdoll 页签 → Armor Detachment → Removed pieces = Break apart，勾 Waist + Collar，Detach Now：躯干一整块挂在身上，袖子撕下；肩口/腰口与身体之间的穿进是否还明显。

### 2026-12-08 批次

- [ ] **站着的敌人不再被玩家顶开**（`Navigation/CrowdAgentParams.cs`、`CrowdMover.Drive(holdGround)`）：原因是 DetourCrowd 每帧的碰撞消解（与更新标志无关）会把重叠的代理推到两者半径之和；玩家作为障碍代理每帧放进人群，于是站着打的敌人被推开（半径 0.5 的被推 0.5–1.0 m，大体型 1.5 的被推 2 m），玩家往里走就一路推。现在敌人没有目标点时（射程内、读条、哨兵站岗）不查碰撞邻居，谁都推不动它；走动的敌人照旧绕开它（离线 `Tests/Navigation` 新增一项：改前 0.50/0.99/2.00 m，改后 0.00）。看：War Generator 刷怪距离 0.5 yalm、攻击射程倍率很大时，开战后敌人原地不动；玩家走进敌人身体里，敌人不让位（身体可以重叠，与游戏一致）。副作用：多只敌人刷在一起时彼此重叠也不再被推开。队友不变（仍会被玩家挤开）。
- [ ] **上一条改为选项，默认关**（`Configuration.EnemyHoldGround = false`，Combat 页 > “Enhanced enemy tactics” 折叠栏 > “Hold ground when standing still”，放在总开关下方、不受总开关禁用，总开关关着也生效）：关 = 与 7e41b8f 之前完全相同（人群参数逐位相同，CombatReplay 金标不变）；开 = 上一条的行为。`Tests/Navigation` 两种模式都断言（关：照旧被推开；开：不动）。看：勾上后玩家走进站着的敌人，敌人不让位；不勾则照旧被挤开。

### 2026-12-08 批次：尸体压在活着的敌人身上

- [ ] **尸体留在站着 / 待机的敌人身上**（分支 `feat/corpse-on-enemy`，AdvancedRagdoll 0.1.0-beta.9，本地包未发布；库分支 `exp/corpse-on-enemy`；离线 `tests/BodyOnCharacter`）。无界面选项。玩家死后让布娃娃倒在站着或待机的敌人背上 / 肩上，精确网格碰撞（Exact character & mount collision）开和关都要看。看：① 敌人站着或待机时尸体能留在身上，不再被呼吸起伏一点点抖下来、不陷进敌人身体；② 被压住的骨骼（背、肩、腰）待机起伏明显变小，尸体离开、或敌人走动 / 转身后约 0.2 s 内回到原动画，没有残留偏移、没有一跳；③ 敌人走动或转身时尸体照旧滑下来，不会被带着走；敌人走过地上的尸体时拖拽和以前一样；④ 被压的敌人死亡时（死亡动画、它自己的布娃娃）不被拉住、不抖；敌人消失 / 重置时不报错；⑤ 头、脸、头发跟着脖子走，不和身体分开；⑥ `dalamud.log` 压着时每 5 秒一行 `CorpseLoad: the corpse held N character(s) still under it in the last 5 s; largest bone offset X cm`，X 是被移动最远的骨骼（离线：人形约 1–2 cm，狼约 5 cm，贝希摩斯类大型怪物的头尾末端可到约 15 cm）。被压住的骨骼连旋转一起被按住（网格碰撞时表面不再随呼吸摇晃），所以被压部位和它下面的头、手臂会跟着“定住”，敌人一动就放开；看这个定住是否显得僵、头脸头发有没有和脖子错开。

### 2026-12-09 批次

- [ ] **玩家推敌人有重量感**（`Navigation/CrowdPush.cs` 新增、`CrowdMover.SetPusher` / `PushAside`、`NpcAiController.ApplyCrowdMotion`、`CombatCompanionManager.Crowd.cs`）：原因：玩家每帧作为障碍代理放进 DetourCrowd，人群的碰撞消解（反编译 DotRecast 2026.3.1 `DtCrowd.HandleCollisions`：4 轮、每轮按重叠 ×0.5×0.7 直接挪 `npos`，不动 `vel`）把撞到的人瞬间以玩家的速度挤开，速度为 0 所以不播走路动画、是滑开的。现在玩家不在人群里，每帧只记位置；被它压到的敌人/队友有自己的推开速度：目标 = 离开玩家方向 × min(上限, 8/s × 重叠深度)，加速度有限（减速快一倍）。重量 ∝ 半径²：半径 0.5 → 上限 5 m/s、加速 20 m/s²；半径 1.5 → 1.67 m/s、2.2 m/s²（数值是先定的，可调）。位移沿走廊在网格上走，之后人群照常分开敌人之间。被推得够快（>0.3 m/s）且自己没在走时播**走路**动画、朝移动方向；读条/动作锁定中只挪位置不换动画；队友被推只播动画、不改 AI 状态。“Hold ground when standing still” 勾上时站着的敌人仍完全不动（离线 0.000 m/s）。离线（`Tests/Navigation`）：改前首帧就到全速（70–177 m/s²）、重叠 ≤0.10 m；改后从 0 起步、封顶，大体型明显更慢，重叠 0.25 m（小怪、步行）到 1.9 m（大怪、跑步穿过），停下后不回弹、分开后 0.25 s 内站定，推向墙和网格边缘都不出网格；CombatReplay 金标全部逐字节相同。看：Combat 页签 > “Enhanced enemy tactics” 折叠栏 > “Hold ground when standing still” **不勾**，走进站着的小怪，它应先慢后快地让开、走着退开而不是滑开，玩家能陷进它身体一点；跑步撞小怪会顶开一段后从它身边/身体穿过；大体型（半径 1.5 左右）明显推不太动、玩家会陷进很深；停下后敌人平稳停住、不弹回、不卡；被推时转身背对玩家走开再转回来是否别扭（如别扭可改成被推时保持朝向目标）；读条中被推不打断读条动画。日志：每 5 s `Crowd: the player pushed actors aside for N actor-frames …, the fastest at X m/s`。副作用：走动中的敌人和队友不再主动绕开玩家（游戏本来允许重叠），撞上后被慢慢推开；队友也一样被推（同一条代码路径）。

### 2026-12-13 批次：队友 / 敌人的护甲脱落与重置恢复

- [ ] **队友 / 敌人的衣物不再消失** → [GEAR_DROP_LIFECYCLE.md](GEAR_DROP_LIFECYCLE.md) “Allies and enemies”：Ragdoll 页签 → **Armor Detachment: Allies and Enemies** 折叠栏勾 Allies / Enemies，Armor Detachment 里表全勾、Hold slip = Loose（用户当前配置）。队友或人形敌人倒地：衣服挂在身上并跟着尸体动（没有撕裂）；日志 `GearDrop: clone idx=… armed (… hanging=True)` 之后有 `… hangs on the body: N bone(s) mirrored …`，不再武装后就没有下文。把队友遣散（War Selector 页签 → On the Field 折叠栏 → Allies 里该队友的 Despawn 按钮）或敌人被单独移除时：挂着的衣物掉到地上，日志 `GearDrop: clone idx=… lost the body it hung on; falling free`，不崩。另看 20 人混战时 `FrameCost:` 行。
- [ ] **重置后穿回衣服**：① 玩家倒地脱衣 → Reset 或 Stop：上衣 / 下装回来，染色不变，日志 `KoStrip: outfit of 0x… (idx=0) put back: 2 slot(s), 0 left as changed since`；其余槽位和 Glamourer 里别的改动不动；脱掉后自己在 Glamourer 换过的槽位不被覆盖（日志里计入 left）。② 战斗中 Reset（队友保留）：War Selector 的目录队友（例：Alphinaud）衣服回来；再次倒地还会再脱。③ 队友被救起：衣服回来，挂在身上的那件掉到地上。④ Stop 再 Start 后新生成的同名 NPC 是穿着衣服的。⑤ 换区 / 登出不恢复（玩家仍是脱掉的样子，与以前一样）。
- [ ] 上两条的已知限制：本次会话之前已经留在 Glamourer 里的 NPC 状态（今天 5 个被接受的队友）不会被清掉，重启游戏或在 Glamourer 里还原即可；玩家用 Detach Now 在模拟之外脱的，也要到下一次 Reset / Stop 才穿回。
- [ ] **Directed 镜头靠近时大型怪物不再消失**（Camera 页签 → Camera mode 选 **Directed**，开始模拟，对着大型怪物把镜头推近 / 绕到它身边）：怪物（尤其原本体型大的）一直画着，与 Duel 时一样；玩家自己镜头贴得很近时仍按游戏原样淡出（这一点与 Duel 不同，有意保留）；坐骑上同理。日志：Directed 模式下模拟开始时一行 `ActiveCamera: keep-visible off -> every character but the player and their mount (Directed) (camera owner …)`，owner 可以是 `None`；模拟结束 / 换模式时一行 `… -> off`；倒下后死亡构图接手时 `-> every character`；Duel 下是 `-> every character`。**2026-12-14 第一版没生效**：闸门按 owner == DynamicCam 开，而用户 Camera 页签 → Directed Camera 折叠栏的 “Combat framing” 关着，Directed 此时从不占相机（owner 一直 None），闸门从没开过；现改为“选了 Directed 且模拟在跑”（与 Duel 只在模拟时跑一致），不看 owner。根因：游戏的 ShouldDrawGameObject 在镜头进入角色自身半径时不画它，Duel 经位姿交接常开强制“画”，Directed 没开。

## 5. 搁置与未完成

- 2026-11-29：胶囊碰撞体（Exact character & mount collision 关）读的是另一个角色写回前的动画骨架，而不是驱动它的布娃娃写的姿态（骑乘死亡录制里坐骑 `j_kosi` 差 12–20 cm）；网格块已改读姿态公告板，胶囊为保持逐位相同没改 → [MESH_COLLIDERS.md](MESH_COLLIDERS.md) §1.3、§7。
- 2026-11-29：标准回放集里 32 份 2026-11-14 的 3 版录制是开着旧 “Accurate” 整网格碰撞录的，旧路径删除后不能再回放（明确拒绝）；可回放的标准集现为 65 份（+5 份私有模块录制需完整版）。要恢复覆盖得开着新选项重录。

- 已知仍未覆盖的泄漏路径（2026-11-15 审查）：战斗中对假敌人用 `<mo>` 宏、右键菜单命令（标记、查看）没有拦；`MouseOverTarget` 不清除。
- 布娃娃关节 Tier A（降维坐标关节）未开始，BEPU2 没有 articulation，需要先做可行性验证；解剖 ROM 系列默认关。
- 人形怪分类（读 sklb 判定、demihuman 补装备）不在当前主线；记录里的分支名是 `feature/humanoid-monster-export`，但本地和远端都找不到这个分支，位置待确认。
- 敌人真实职业技能的残留：武器完全独占模型集的命名 NPC 只普攻；队友仍用旧技能模板；华丽的伤害 oGCD 未纳入。
- Action Mode 后续：没有专门的闪避动画；远程敌人打空不放投射物；连段各段动画不变。
- 2026-10-24 审查中子代理报告、未经复核的问题：AoE 主目标死后不扩散、telegraph 形状恒为圆。（同批的“槽位丢人”随旧编队规划器在 2026-11-13 删除而作废。）
- 语音：已证明的配对基本到顶，剩下约 3800 条只能人工试听；男声胜利台词仍少。
- 骨架链表崩溃：渲染钩子里另有两处 `NotifyTransformChanged`（仅过渡期写）尚未移到 framework tick，若崩溃再现优先改它们。
- 招架静音按 idx 39/40 判定；若发现别的声音被误静音，再加 .scd 路径判定。
- 凸包拟合未覆盖手臂、小腿、手脚。
- `Tests/MeshStress` 在 2026-11-09 改动前就失败（`guarded_blowup`），未处理。

## 6. 本轮工作区

一轮结束时：把持久的决定、教训、待验证、搁置项分别折叠进 §2–§5（一条一行，带日期和提交号），然后把下面各栏清空回模板。（重构 I 的工作区已于 2026-11-15 折叠：决定进 §2“重构 / 库”，待验证在 §4“重构”，没做完的在 [REFACTOR_PLAN.md](REFACTOR_PLAN.md) §4.9；过程见 git 历史。）

### 任务

重构 II（2026-11-15 开始，用户明确开工；插件分支 `refactor/architecture`，库仓库 `main`）。目标是做完 [REFACTOR_PLAN.md](REFACTOR_PLAN.md) §4.9 的遗留，行为仍须逐位一致：
- 库：R2-L1 目录改为 `src/` + `tests/`、修失效文档链接、补掉落武器金样；之后 A6 组件拆分分 10–15 个小阶段（先自成一体的子系统：水、头发、网格体积、抓取、地面、武器接触网格，最后核心与 `SimulationContext`），每阶段 97/97 回放；可选：扩大公开 API（§2.3）。
- 插件：R2-P1 做完 B8（模块拿窄设置接口）与 B7（构造注入、`RuleParts` 构造参数、队友回调进 `CombatEvents`）；R2-P2 修 REFACTOR_PLAN §6 的小问题。
- A6 审查节奏（2026-11-15，用户裁决）：每三步一次独立审查。每步仍须 97/97 回放、掉落武器金样、含私有模块的完整版编译，协调者看完 diff 即提交；审查读已提交的三步，与下一步实现并行；审查通过前不发版。用户中途不进游戏，最后统一验证。
- 每次库改动由协调者发版（打标签后需用户在 GitHub Actions 批准 `release` 环境），插件再升级包版本。

### 发出的简报

| 子代理 | 角色 | 范围 | 状态 |
| --- | --- | --- | --- |
| 实现者 | R2-L1 库目录、失效链接、掉落武器金样 | 库仓库；插件只建临时 worktree 跑回放 | 已提交（库 `0918f6b`） |
| 实现者 | R2-A6-1 组件模式与共享上下文；先拆水、头发、武器接触网格 | 库仓库；插件只建临时 worktree | 进行中（2026-11-15） |
| 实现者 | R2-P1 插件 B8 窄设置接口 + B7 构造注入 | 插件主检出 `CombatSimulator/`、`Tests/` | 已提交 |
| 审查者 | R2-P1 独立复查 | 只读 | 可合并（低级意见 4 条，均非行为变化） |
| 实现者 | R2-P2 小问题与 P1 尾巴 | 插件主检出 | 已提交（协调者复查） |
| 实现者 | R2-A6-1 → 见上 | — | 实现完成，独立审查中 |

### 子代理报告要点

- 2026-11-15 · 库 A6-1…A6-5 与两条金样（`WeaponDropGolden`、`CollapseGolden`）在库 main（`aff86c2`）：18 个组件，`CoreCalls` 9→18→14；A6-2/3、A6-4/5 两两并行、协调者合并（冲突只在登记处），合并后各自全套验证（回放三模式 97/97、扩展点 6/6、两份金样、完整版编译）。A6-1 与 A6-2…A6-5 两次独立审查：无行为问题。审查意见：站立支撑、外部刚体、抓取、受击、挥击无离线覆盖 → 补 `ContactGolden`（从 A6-2 之前的 `96ceef1` 生成）；组件不调录制接口、组件间不经 `CoreCalls` 互读；ARCHITECTURE §8 有一处注释打断表格、两处总述过时。
- 2026-11-15 · 过场镜头研究（`Tests/CutsceneCamera`，`4d0e5a1`、`0738eeb`）：`.cutb` 里 TMB 时间轴的 C004 是镜头，曲线组含眼位/注视点链与 FOV；挂接槽编号是种族 `.eid` 绑定点（9210 个挂接镜头视线离头部中位 4.8°）；无条件轨道后者覆盖前者可铺满 92.8% 时间轴；约 2.4 万个跟拍镜头。FOV 垂直/水平、c117 滚转待游戏内被动探针定标。用户：只要跟拍镜头。

- 2026-11-15 · R2-P2 · 完成。① 敌人打队友时日志写队友名（打玩家仍是 "→ You"）；② 队友 potency 0 走完整公式那条路径在生产中走不到（克隆队友固定威力、收编 NPC 只收 Potency>0 的技能、怪物技能 ≥1、普攻威力都非 0），已删，敌我同一条结算规则；③ 删 `HasActiveCompanions`；④ 库内本就读每步前的设置副本，插件唯一一处（`DismembermentController` 交给库的接触预算委托）改读副本；⑤ `BattleRuleSet.IsBound`（未绑定时结算拿到 null）、DPS 窗口常量合一、`ICorpseQuery` 移到 `Combat/` 并构造注入队友管理器（删 4 个后赋值属性）、`NpcAiController` 构造注入 `collectPartyPositions`、PluginOrder 默认基线改 `e50250f`。检查：两种构建 0 错误；PluginOrder 对 e50250f/9d089c4/ddd210b ALL EQUAL（R2-P2 清单 7/7）；CombatReplay 重录 `settlement.txt` 后 19/19（差异来源逐项核实：只来自 ①② 的 harness 事件，② 的 p0 事件生产中走不到）；RagdollReplay 97/97；其余全过。遗留：界面“Damage Multiplier”及暴击/直击开关只作用于玩家自己的技能，帮助文字却写“所有攻击”（待用户定）；`NpcCorpseFootIkSolver.CorpseSupportHeightProvider` 仍后赋值。

- 2026-11-15 · R2-P1 · 完成，审查可合并。新 `Combat/CombatRoster.cs`；选目标服务、规则组在引擎之前创建并构造注入，`CombatEngine.RuleParts` 只读；引擎 7 个后赋值委托删 6 个，保留 `ResolveNpcTarget`（敌人选目标读队友管理器自身状态，搬走只换环）；窄设置接口在 `Configuration.SettingsViews.cs`、`Action/ActionCombatSettings.cs`、`Gui/OverlaySettings.cs`、`Composition/ModuleSettings.cs`，读写设置的系统与 Camera/Presentation/Combat 模块里的写设置步骤仍拿整个配置。检查：两种构建 0 错误；PluginOrder 对 `9d089c4` ALL EQUAL（新增 10 项构造顺序改动清单，每项须恰好命中一次）；CombatReplay 19/19；CorpseSeizure 95；其余全过。审查低级意见：规则组在队友管理器 `Bind` 前已交给引擎（`HitSettlement` 的判空不再兜底，目前没有这种路径）；`RecentDpsWindowSeconds` 两份；CombatReplay 用假引擎，不覆盖生产引擎直调选目标那几行；PluginOrder 默认基线 9ea6cba 因 e50250f 已不相等。仍是后赋值的：`LordBodyPosition`、`BodyPositionOf`、`CorpseSupportHeightProvider`（设计打算由 `ICorpseQuery` 注入）、`IsSourceEnemy`、`NpcAiController.CollectPartyPositions`。

- 2026-11-15 · R2-L1 · 完成。库源码移到 `src/AdvancedRagdoll/`（34 个 partial 进 `Ragdoll/`），库代码只改注释；19 处外链改指库自己的 `docs/ARCHITECTURE.md`；新增 `tests/WeaponDropGolden`（4 个合成场景，逐帧逐字节对金样，金样在搬迁前生成，跨 6 个进程一致；改一个常数 0.0001 在第 22 帧被抓到）；回放 97/97。遗留：金样可能只在 Windows 上逐位一致（CI 放 windows-latest，待看 runner 结果）；库里仍有几处注释提插件类名、插件路径和命令；`WeaponMeshGeometry.Fit` 用 `HashSet<Vector3>` 收顶点，实测稳定。

### 待用户裁决


- 哪些功能的物理部分进公开的库。

### 日志（新的在上）

- 2026-11-15 · 用户裁决：部件分离（肢解）的物理先不进公开库。
- 2026-11-15 · 重构 II 开工（用户指令“两个 repo 都开工”）；R2-L1、R2-P1 并行派出。
