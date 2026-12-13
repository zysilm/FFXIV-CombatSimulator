using System.Numerics;
using CombatSimulator.ActionCombat;
using CombatSimulator.Animation;
using CombatSimulator.Npcs;
using CombatSimulator.Simulation;

// Offline checks for enemy-skill geometry. Each section names the production rule it pins.
int checks = 0;
void Check(bool ok, string message) { checks++; if (!ok) throw new Exception(message); }

var timing = new NpcStrikeTiming();
Check(timing.Frame == 0, "missing cue");
timing.FlyText(20);
Check(timing.Frame == 20, "single fly text");
timing.Impact(19);
Check(timing.Frame == 19, "corroborating target effect");
timing.Impact(19);
Check(timing.Frame == 19, "same-frame duplicate");
timing.Impact(23);
Check(timing.Frame == 0, "multiple impacts");
timing = default;
timing.FlyText(21);
timing.Impact(11);
Check(timing.Frame == 0, "conflicting cues");
timing = default;
timing.FlyText(20);
timing.Reject();
Check(timing.Frame == 0, "projectile");
timing = default;
timing.FlyText(15);
timing.FlyText(25);
Check(timing.Frame == 0, "multi-hit");
foreach (int frame in new[] { 0, 8, 46 })
    Check(NpcStrikeTiming.Plan(frame, .39f, 0) == (.39f, 0f), "fallback");
Check(NpcStrikeTiming.Plan(30, .39f, 3) == (1f, 2f), "cast duration preserved");
Check(NpcStrikeTiming.Plan(30, .39f, .5f) == (1f, 0f), "swing cannot land before cue");

timing = default;
timing.FlyText(26);
timing.Impact(24);
timing.Impact(9);
timing.Impact(24);
timing.Attack(8);
Check(timing.Contacts().Length == 0, "uncorroborated second effect");
timing.Attack(24);
Check(timing.Contacts().SequenceEqual(new[] { 9, 24 }), "ordered distinct contacts");
timing.Reject();
Check(timing.Contacts().Length == 0, "reject projectile chain");
const string rush = "chara/action/mon_sp/m0057/mon_sp006.tmb";
Check(NpcMotionCues.Lookup(rush, 0xC3EB09C7).SequenceEqual(new[] { 16, 30, 70 }), "rush");
Check(NpcMotionCues.Lookup(rush, 1).Length == 0, "changed timeline");
Check(NpcStrikeTiming.Plan(30, .39f, 3, 2) == (1f, 2.5f), "fast animation");
Check(NpcStrikeTiming.Plan(60, .39f, 5, .5f, true) == (2f, 1f), "slow special");
Check(NpcStrikeTiming.Rate(0) == 0 && NpcStrikeTiming.Rate(float.NaN) == 1, "hitstop and invalid rate");

// ---- CastType mapping (measured on the Action sheet; see CastTypeMapping doc) ----
Check(CastTypeMapping.Map(1, 3, true) == AoeShape.Single, "1 single");
Check(CastTypeMapping.Map(2, 25, true) == AoeShape.Circle, "aimed type 2 (Fire II) is target-centred");
Check(CastTypeMapping.Map(2, 0, false) == AoeShape.CircleSelf, "Range-0 type 2 (Overpower) is caster-centred");
Check(CastTypeMapping.Map(2, 3, false) == AoeShape.CircleSelf, "self-targeted monster type 2 (Realm Shaker rng 3) is caster-centred");
Check(CastTypeMapping.Map(3, 0, false) == AoeShape.Cone && CastTypeMapping.Map(13, 3, false) == AoeShape.Cone, "3/13 cones");
Check(CastTypeMapping.Map(4, 0, false) == AoeShape.Line && CastTypeMapping.Map(12, 0, false) == AoeShape.Line, "4/12 rects");
Check(CastTypeMapping.Map(8, 100, true) == AoeShape.Line && CastTypeMapping.IsCharge(8), "8 charge is a rect");
Check(CastTypeMapping.Map(5, 0, false) == AoeShape.CircleSelf, "5 caster circle");
Check(CastTypeMapping.Map(10, 0, false) == AoeShape.Donut, "10 donut");
Check(CastTypeMapping.Map(6, 100, false) == AoeShape.Single && CastTypeMapping.Map(11, 0, false) == AoeShape.Single, "6/11 stay single");
Check(CastTypeMapping.Map(2) == AoeShape.Circle, "context-free 2 keeps the aimed form");
Check(CastTypeMapping.AddsCasterHitbox(3) && CastTypeMapping.AddsCasterHitbox(4) && CastTypeMapping.AddsCasterHitbox(5), "3/4/5 add hitbox");
Check(!CastTypeMapping.AddsCasterHitbox(12) && !CastTypeMapping.AddsCasterHitbox(13) && !CastTypeMapping.AddsCasterHitbox(2), "12/13/2 do not");
Check(CastTypeMapping.ParseConeAngleDeg("gl_fan090_1bf") == 90, "fan090");
Check(CastTypeMapping.ParseConeAngleDeg("er_gl_fan120_1bf") == 120, "er fan120");
Check(CastTypeMapping.ParseConeAngleDeg("gl_fan270_1bf") == 270, "fan270");
Check(CastTypeMapping.ParseConeAngleDeg("general_1bf") == 90 && CastTypeMapping.ParseConeAngleDeg(null) == 90 && CastTypeMapping.ParseConeAngleDeg("xfan") == 90, "fallback 90");

// ---- Geometry primitives ----
var o = Vector3.Zero;
var fwd = new Vector3(0, 0, 10);
Check(CombatGeometry.IsInsideConeAngle(o, fwd, new Vector3(0, 0, 5), 6, 90), "cone centre");
Check(!CombatGeometry.IsInsideConeAngle(o, fwd, new Vector3(4, 0, 2), 6, 90), "outside 90 cone at 63deg");
Check(CombatGeometry.IsInsideConeAngle(o, fwd, new Vector3(4, 0, 2), 6, 150), "inside 150 cone at 63deg");
Check(CombatGeometry.IsInsideConeAngle(o, fwd, new Vector3(2, 0, 2), 6, 90) == CombatGeometry.IsInsideCone(o, fwd, new Vector3(2, 0, 2), 6), "90 deg equals legacy cone");
Check(CombatGeometry.IsInsideDonut(o, new Vector3(5, 0, 0), 3, 8) && !CombatGeometry.IsInsideDonut(o, new Vector3(1, 0, 0), 3, 8), "donut hole is safe");
Check(!CombatGeometry.IsInsideDonut(o, new Vector3(9, 0, 0), 3, 8), "donut outer edge");

// ---- Monster kit selection (rows copied from the m0001 spider family) ----
MonsterActionCandidate Row(uint id, string name, byte ct, float rng, float r, float x, float cast, float recast,
    uint cat = 3, uint atk = 3, bool hostile = false, bool omen = false, ushort tl = 0, bool allies = false)
    => new(id, name, ct, rng, r, x, cast, recast, cat, atk, hostile, allies, false, omen, tl == 0 ? (ushort)id : tl);
var spider = new[]
{
    Row(327, "Sticky Web", 1, 3, 0, 0, 0, 6, atk: 0, hostile: true),          // status only
    Row(329, "Deadly Thrust", 1, 3, 0, 0, 0, 6, atk: 2, hostile: true, tl: 50),
    Row(330, "Deadly Thrust", 1, 3, 0, 0, 0, 6, atk: 0, hostile: true, tl: 50), // same timeline
    Row(697, "Realm Shaker", 5, 0, 6, 0, 0, 20),
    Row(701, "Silkscreen", 4, 0, 15, 4, 2.5f, 30, atk: 5, omen: true),
    Row(702, "Deadly Thrust", 2, 0, 60, 0, 2, 20),                            // room-wide
    Row(704, "Tail Molt", 1, 0, 0, 0, 0, 0, cat: 0, atk: 0),
    Row(900, "Heal Self", 2, 0, 5, 0, 0, 10, allies: true),
    Row(901, "Charge", 8, 100, 0, 8, 4, 0, hostile: true, omen: true),
    Row(902, "Queasy Cloud", 5, 0, 6, 0, 0, 6, atk: 0),
};
var kit = MonsterKitBuilder.Select(spider, 3);
Check(kit.Count == 3, $"spider kit size {kit.Count}");
Check(kit[0].ActionId == 701, "telegraphed Silkscreen leads");
Check(kit.Any(k => k.ActionId == 697), "Realm Shaker kept");
Check(kit.Count(k => k.Name == "Deadly Thrust") == 1 && kit.Any(k => k.ActionId == 329), "one damaging Deadly Thrust (single)");
Check(!kit.Any(k => k.ActionId is 327 or 702 or 704 or 900 or 901 or 902), "status/room-wide/utility/ally/charge rows dropped");
Check(MonsterKitBuilder.Select(spider, 1).Single().ActionId == 701, "max 1 keeps the best area skill");
Check(MonsterKitBuilder.Select(spider, 0).Count == 0, "max 0 empty");
Check(MonsterKitBuilder.Select(Array.Empty<MonsterActionCandidate>(), 3).Count == 0, "empty family");
var cone = Row(317, "Foul Breath", 3, 0, 6, 0, 2.5f, 6, atk: 6, omen: true);
Check(MonsterKitBuilder.EngageRange(cone) is >= 2.5f and <= 5f, "cone engage stays in melee");
Check(MonsterKitBuilder.EngageRange(spider[1]) == 3f, "single engage melee");
Check(MonsterKitBuilder.Cooldown(cone) == 12.5f, "cooldown floor 10 + cast");
Check(MonsterKitBuilder.Potency(5000, 110, true, 2.5f) == 330 && MonsterKitBuilder.Potency(10, 110, true, 0) == 154, "potency band");
Check(MonsterKitBuilder.Potency(5000, 110, false, 0) == 220, "instant ceiling 2x");

// ---- Model-family attack animation pool (rows copied from the sheet) ----
// Telega (d1012 Qiqirn escape teleport): hostile-targetable but no attack type and an ally flag.
var telega = Row(1001, "Telega", 1, 31, 0, 0, 0, 0, cat: 2, atk: 0, hostile: true, allies: true);
Check(!MonsterKitBuilder.IsUsable(telega) && !MonsterKitBuilder.IsAnimationUsable(telega), "Telega never borrowed");
var autoRow = Row(27431, "attack", 1, 3, 0, 0, 0, 0, cat: 1, atk: 5, hostile: true);      // m0713 own auto-attack
Check(!MonsterKitBuilder.IsUsable(autoRow) && MonsterKitBuilder.IsAnimationUsable(autoRow), "category-1 attack: animation only");
var inkRow = Row(2318, "Ink", 1, 100, 0, 0, 0, 0, cat: 4, atk: 5, hostile: true);         // m0112 single-target ability
Check(!MonsterKitBuilder.IsUsable(inkRow) && MonsterKitBuilder.IsAnimationUsable(inkRow), "category-4 single attack: animation only");
var hydroArea = Row(28391, "Hydroshot", 2, 20, 5, 0, 3, 0, cat: 4, atk: 5, hostile: true); // d1007 area ability
Check(!MonsterKitBuilder.IsAnimationUsable(hydroArea), "category-4 area ability stays out");
Check(!MonsterKitBuilder.IsAnimationUsable(Row(5, "attack", 1, 3, 0, 0, 8, 0, cat: 1, atk: 5, hostile: true)), "long cast stays out");
Check(MonsterKitBuilder.IsAnimationUsable(cone) && !MonsterKitBuilder.IsAnimationUsable(spider[0]), "kit rows keep their verdict");

// ---- Telegraph snapshot: what is drawn is what hits ----
var caster = new Vector3(10, 0, 10);
var tgt = new Vector3(10, 0, 14);       // 4y north (+Z) of the caster
const float hb = 1.0f;
// Foul Breath: CastType 3, r6, 90° → cone from the caster, reach 6 + hitbox.
var breath = TelegraphShape.Build(AoeShape.Cone, 3, 6, 0, 90, 0, caster, hb, tgt, 2.5f);
Check(breath.Kind == TelegraphKind.Cone && breath.Origin == caster && breath.IsArea, "cone anchored on caster");
Check(MathF.Abs(breath.Rotation) < 1e-4f, "cone faces +Z target (yaw 0)");
Check(breath.Contains(tgt) && breath.Contains(new Vector3(10, 0, 16.9f)), "target and 6.9y ahead inside (hitbox added)");
Check(!breath.Contains(new Vector3(10, 0, 17.2f)), "beyond reach");
Check(!breath.Contains(new Vector3(10, 0, 8)), "behind the caster is safe");
Check(!breath.Contains(new Vector3(14, 0, 11)), "side step out of a 90° cone");
Check(breath.Contains(caster), "standing on the caster's centre");
var wide = TelegraphShape.Build(AoeShape.Cone, 13, 6, 0, 270, 0, caster, hb, tgt, 2.5f);
Check(wide.Contains(new Vector3(14, 0, 9.5f)) && wide.Radius == 6, "270° cone reaches behind; type 13 adds no hitbox");
// Yaw convention: target due east (+X) → yaw +90°.
var east = TelegraphShape.Build(AoeShape.Cone, 13, 6, 0, 60, 0, caster, 0, new Vector3(15, 0, 10), 2.5f);
Check(MathF.Abs(east.Rotation - MathF.PI / 2) < 1e-4f && east.Contains(new Vector3(14, 0, 10)) && !east.Contains(new Vector3(10, 0, 14)), "yaw = atan2(dx, dz)");
// Silkscreen: CastType 4 rect 15 long, 4 wide.
var silk = TelegraphShape.Build(AoeShape.Line, 4, 15, 4, 90, 0, caster, hb, tgt, 2.5f);
Check(silk.Kind == TelegraphKind.Rect && silk.Contains(new Vector3(11.9f, 0, 25.5f)) && !silk.Contains(new Vector3(12.1f, 0, 20)), "rect width/length");
Check(!silk.Contains(new Vector3(10, 0, 9)), "rect does not extend behind");
// Charge (8): EffectRange 0 → reaches the target.
var charge = TelegraphShape.Build(AoeShape.Line, 8, 0, 8, 90, 0, caster, hb, tgt, 2.5f);
Check(charge.IsArea && charge.Contains(tgt) && charge.Radius > 4, "charge reaches target");
// Self circle (5) vs target circle (2 aimed).
var pbaoe = TelegraphShape.Build(AoeShape.CircleSelf, 5, 6, 0, 90, 0, caster, hb, tgt, 2.5f);
Check(pbaoe.Origin == caster && pbaoe.Radius == 7, "type 5 on caster + hitbox");
var fire2 = TelegraphShape.Build(AoeShape.Circle, 2, 5, 0, 90, 0, caster, hb, tgt, 2.5f);
Check(fire2.Origin == tgt && fire2.Radius == 5, "aimed circle on target, no hitbox");
var donut = TelegraphShape.Build(AoeShape.Donut, 10, 10, 0, 90, 4, caster, hb, tgt, 2.5f);
Check(!donut.Contains(new Vector3(12, 0, 10)) && donut.Contains(new Vector3(16, 0, 10)), "donut hole");
// Single target / sizeless → legacy 2.5y circle on the target, not an area.
var single = TelegraphShape.Build(AoeShape.Single, 1, 0, 0, 90, 0, caster, hb, tgt, 2.5f);
Check(!single.IsArea && single.Origin == tgt && single.Radius == 2.5f, "single fallback circle");
Check(!TelegraphShape.Build(AoeShape.Cone, 3, 0, 0, 90, 0, caster, hb, tgt, 2.5f).IsArea, "sizeless cone falls back");
// Snapshot is fixed: the shape does not follow a target that moves after commit.
var moved = new Vector3(14, 0, 10);
Check(!breath.Contains(moved), "moving out after snapshot dodges");

// ---- Auto-attack that borrowed a family row: its area is the row's (EnemyAttackArea) ----
// Rows as ActionDataProvider reads them (shape from CastType, cone angle from the omen, donut hole 0.4 R).
var foulBreath = new ActionArea(AoeShape.Cone, 3, 6, 0, 90, 0);
var realmShaker = new ActionArea(AoeShape.CircleSelf, 5, 6, 0, 90, 0);
var silkscreen = new ActionArea(AoeShape.Line, 4, 15, 4, 90, 0);
var aimedCircle = new ActionArea(AoeShape.Circle, 2, 5, 0, 90, 0);
var ring = new ActionArea(AoeShape.Donut, 10, 10, 0, 90, 4);
var swing = new ActionArea(AoeShape.Single, 1, 0, 0, 90, 0);
TelegraphShape Auto(ActionArea? borrowed) =>
    EnemyAttackArea.Snapshot(EnemyAttackArea.Source(true, null, borrowed), 0f, caster, hb, tgt, 2.5f);
// Borrowed area row → the same shape a real skill with that row gets (one path: TelegraphShape.Build).
var autoBreath = Auto(foulBreath);
Check(autoBreath == breath, "borrowed cone = the skill's cone (caster-anchored, aimed at the target, hitbox added)");
Check(Auto(realmShaker) == pbaoe, "borrowed type 5 = caster circle + hitbox");
Check(Auto(silkscreen) == silk, "borrowed rect from the caster toward the target");
Check(Auto(aimedCircle) == fire2, "borrowed aimed circle sits on the target");
Check(Auto(ring) == donut, "borrowed donut on the caster");
// The hit resolves against exactly that area: an ally beside the target inside the cone is struck, one behind the caster is not.
Check(EnemyAttackArea.HitArea(true, autoBreath) is { } hitArea && hitArea == autoBreath, "hit uses the drawn area");
var allyInside = new Vector3(11, 0, 15);
var allyBehind = new Vector3(10, 0, 7);
Check(autoBreath.Contains(allyInside) && !autoBreath.Contains(allyBehind), "allies in the area are hit, others not");
// Single-target row, family timeline without a row (ActionId 0 → no data), plain auto → the 2.5 m circle on the target.
foreach (var (what, borrowed) in new (string, ActionArea?)[] { ("single-target row", swing), ("no row", null) })
{
    var circle = Auto(borrowed);
    Check(!circle.IsArea && circle.Kind == TelegraphKind.Circle && circle.Origin == tgt && circle.Radius == 2.5f, $"{what}: circle");
    Check(EnemyAttackArea.HitArea(true, circle) == null, $"{what}: hits the primary only");
}
// An auto-attack never takes the request's skill row; a skill keeps its own row (borrowed ignored).
Check(EnemyAttackArea.Source(true, foulBreath, null) == null, "auto ignores a skill row");
Check(EnemyAttackArea.Source(false, silkscreen, foulBreath) == silkscreen, "skill keeps its own row");
Check(EnemyAttackArea.Source(false, null, foulBreath) == null, "skill without data stays a circle");
// A sized single-target skill still becomes a caster circle (ProcessNpcAction's reading).
var sized = EnemyAttackArea.Snapshot(swing, 4f, caster, hb, tgt, 2.5f);
Check(sized.IsArea && sized.Origin == caster && sized.Radius == 4f, "request radius → caster circle");
// Real shapes off: TelegraphSystem takes no snapshot (HasShape false) → no area, the legacy circle.
Check(EnemyAttackArea.HitArea(false, autoBreath) == null, "real shapes off → circle, primary only");
// Size limit: what the kit already caps (radius 15, length 20), plus rectangle width 15.
Check(EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.CircleSelf, 5, 15, 0, 90, 0)), "15 m circle kept");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.CircleSelf, 2, 30, 0, 90, 0)), "30 m circle → circle");
Check(EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 12, 20, 6, 90, 0)), "20 x 6 line kept (Ultima Blow)");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 12, 20, 40, 90, 0)), "40 m wide sweep (m0934) → circle");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 4, 25, 4, 90, 0)), "25 m line → circle");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 8, 0, 8, 90, 0)), "charge → circle");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.GroundCircle, 7, 5, 0, 90, 0)), "ground circle → circle");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Cone, 3, 0, 0, 90, 0)), "sizeless cone → circle");
Check(!Auto(new ActionArea(AoeShape.Line, 12, 20, 40, 90, 0)).IsArea, "oversized borrowed row draws the circle");

// ---- HP phases ----
var phased = new List<NpcSkill>
{
    new() { ActionId = 1, Name = "Bite", Potency = 150, Cooldown = 10, NativeCastTime = 0 },
    new() { ActionId = 2, Name = "Breath", Potency = 300, Cooldown = 12, NativeCastTime = 2.5f, Radius = 6 },
    new() { ActionId = 3, Name = "Quake", Potency = 280, Cooldown = 20, NativeCastTime = 3.5f, Radius = 8 },
};
EnemyPhasePlanner.Apply(phased);
Check(phased.Single(s => s.ActionId == 3 && s.HpThreshold < 1f && !s.Name.Contains("Enraged")).HpThreshold == 0.5f, "longest area cast gated at 50%");
Check(phased.Count(s => s.HpThreshold >= 1f) == 2, "the rest stays usable at full HP");
var enraged = phased.Single(s => s.Name.EndsWith("(Enraged)"));
Check(enraged.ActionId == 3 && enraged.HpThreshold == 0.3f && enraged.Potency == 420 && enraged.Cooldown == 30, "enrage copies the biggest area skill");
var solo = new List<NpcSkill> { new() { ActionId = 9, Name = "Slam", Potency = 200, Cooldown = 10, NativeCastTime = 3 } };
EnemyPhasePlanner.Apply(solo);
Check(solo[0].HpThreshold == 1f && solo.Count == 2 && solo[1].HpThreshold == 0.3f, "single skill not gated, still gets an enrage");
var empty = new List<NpcSkill>();
EnemyPhasePlanner.Apply(empty);
Check(empty.Count == 0, "empty kit untouched");
// Clones own their runtime state.
var original = new NpcSkill { ActionId = 5, CooldownRemaining = 3 };
Check(original.CloneDefinition().CooldownRemaining == 0, "clone resets cooldown");

Console.WriteLine($"MonsterSkills: {checks} checks passed.");
