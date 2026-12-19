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
Check(timing.Frame == 0, "unreadable timeline");
// A projectile strikes at its fly text (Gyges' Catapult, d1009 mon_sp008: launch f8, target effect f39, C011 f40);
// its target effects neither move nor void it, and it is never a burst or a motion cue.
timing = default;
timing.FlyText(40);
timing.Projectile();
timing.Attack(8);
timing.Impact(8);
timing.Impact(39);
Check(timing.Frame == 40 && timing.IsProjectile, "projectile: strike at the fly text");
Check(timing.Rejected && timing.Contacts().Length == 0, "projectile: no burst, no motion cue");
timing = default;
timing.FlyText(50);
timing.Projectile();
Check(timing.Frame == 50, "projectile fly text at frame 50");
timing = default;
timing.FlyText(61);
timing.Projectile();
Check(timing.Frame == 0, "projectile fly text past frame 60: fixed windup");
timing = default;
timing.FlyText(15);
timing.FlyText(25);
timing.Projectile();
Check(timing.Frame == 0, "projectile with two fly texts: fixed windup");
timing = default;
timing.FlyText(40);
timing.Projectile();
timing.Reject();
Check(timing.Frame == 0, "unreadable projectile timeline");
timing = default;
timing.FlyText(15);
timing.FlyText(25);
Check(timing.Frame == 0, "multi-hit");
foreach (int frame in new[] { 0, 8, 61 })
    Check(NpcStrikeTiming.Plan(frame, .39f, 0) == (.39f, 0f), "fallback");
Check(NpcStrikeTiming.Plan(30, .39f, 3) == (1f, 2f), "cast duration preserved");
Check(NpcStrikeTiming.Plan(30, .39f, .5f) == (1f, 0f), "swing cannot land before cue");

Check(NpcStrikeTiming.Release(.5f, 1f, 2f) == (2f, 2.5f), "release within existing windup");
Check(NpcStrikeTiming.Release(2f, .5f, 0f) == (1.5f, 0f), "long flight extends only lead-in");

timing = default;
timing.FlyText(26);
timing.Impact(24);
timing.Impact(9);
timing.Impact(24);
timing.Attack(8);
Check(timing.Contacts().Length == 0, "uncorroborated second effect");
timing.Attack(24);
Check(timing.Contacts().SequenceEqual(new[] { 9, 24 }), "ordered distinct contacts");
var chain = timing;
chain.Projectile();
Check(chain.Contacts().Length == 0, "a projectile chain is not a burst");
timing.Reject();
Check(timing.Contacts().Length == 0, "an unreadable chain is not a burst");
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
// ---- Omen details (CastTypeMapping.Details): what the game's ground marker draws ----
Check(CastTypeMapping.ParseConeAngleDeg("gl_fan090_1bf") == 90, "fan090");
Check(CastTypeMapping.ParseConeAngleDeg("er_gl_fan120_1bf") == 120, "er fan120");
Check(CastTypeMapping.ParseConeAngleDeg("gl_fan270_0100af") == 270, "fan270 with a trailing number");
Check(CastTypeMapping.ParseConeAngleDeg("m0070_fan180_0h") == 180 && CastTypeMapping.ParseConeAngleDeg("x6d3_b1_fan240_p1") == 240, "family fans");
Check(CastTypeMapping.ParseConeAngleDeg("gl_fan020_0f") == 20, "fan020");
Check(CastTypeMapping.ParseConeAngleDeg("general_1bf") == null && CastTypeMapping.ParseConeAngleDeg(null) == null && CastTypeMapping.ParseConeAngleDeg("xfan") == null, "no fan angle");
Check(CastTypeMapping.ParseDonutInnerFraction("gl_sircle_2010bf") == 0.5f, "sircle 20/10");
Check(CastTypeMapping.ParseDonutInnerFraction("gl_sircle_6005at1") == 5f / 60f, "sircle 60/5");
Check(CastTypeMapping.ParseDonutInnerFraction("er_sicle_4010_n1") == 0.25f && CastTypeMapping.ParseDonutInnerFraction("gl_circle4006_o0g") == 0.15f, "sicle / circle spellings");
Check(CastTypeMapping.ParseDonutInnerFraction("m0237_don3010_o0m1") == 1f / 3f && CastTypeMapping.ParseDonutInnerFraction("m0830_donut50_7_dark_01k1") == 7f / 50f, "family donuts");
Check(CastTypeMapping.ParseDonutInnerFraction("m0559donut_o0v") == null && CastTypeMapping.ParseDonutInnerFraction("general_1bf") == null && CastTypeMapping.ParseDonutInnerFraction("gl_circle_water01e1") == null, "no radii");
Check(CastTypeMapping.OmenKind("gl_fan120_1bf") == AoeShape.Cone && CastTypeMapping.OmenKind("gl_sircle_3020bf") == AoeShape.Donut &&
      CastTypeMapping.OmenKind("general02f") == AoeShape.Line && CastTypeMapping.OmenKind("er_general_1f") == AoeShape.Circle &&
      CastTypeMapping.OmenKind("m0119_trap_01t") == null, "omen kinds");
var fan120 = CastTypeMapping.Details(AoeShape.Cone, 8, 0, "gl_fan120_1bf");
Check(fan120.ConeAngleDeg == 120 && fan120.Fallback == null, "cone angle from the omen");
var bareCone = CastTypeMapping.Details(AoeShape.Cone, 8, 0, null);
Check(bareCone.ConeAngleDeg == 90 && bareCone.Fallback != null, "cone without a fan omen: 90, reported");
var ring2010 = CastTypeMapping.Details(AoeShape.Donut, 20, 0, "gl_sircle_2010bf");
Check(ring2010.InnerRadius == 10 && ring2010.Fallback == null, "donut hole from the omen");
var ring6005 = CastTypeMapping.Details(AoeShape.Donut, 60, 0, "gl_sircle_6005at1");
Check(MathF.Abs(ring6005.InnerRadius - 5) < 1e-4f, "60/5 donut hole 5 m");
var bareRing = CastTypeMapping.Details(AoeShape.Donut, 10, 0, "");
Check(bareRing.InnerRadius == 4 && bareRing.Fallback != null, "donut without radii: 0.4 R, reported");
Check(CastTypeMapping.Details(AoeShape.Line, 40, 8, "general02f") is { Width: 8, Fallback: null }, "rect width = XAxisModifier");
Check(CastTypeMapping.Details(AoeShape.Line, 40, 0, "general02f") is { Width: 4, Fallback: not null }, "rect width 0: 4 m, reported");
Check(CastTypeMapping.Details(AoeShape.CircleSelf, 6, 0, "general_1bf").Fallback == null, "circles need nothing");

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
// Rows as ActionDataProvider reads them (shape from CastType, cone angle and donut hole from the omen).
var foulBreath = new ActionArea(AoeShape.Cone, 3, 6, 0, 90, 0);
var realmShaker = new ActionArea(AoeShape.CircleSelf, 5, 6, 0, 90, 0);
var silkscreen = new ActionArea(AoeShape.Line, 4, 15, 4, 90, 0);
var aimedCircle = new ActionArea(AoeShape.Circle, 2, 5, 0, 90, 0);
var ring = new ActionArea(AoeShape.Donut, 10, 10, 0, 90, 4);
var singleRow = new ActionArea(AoeShape.Single, 1, 0, 0, 90, 0);
const float autoRange = 3f;   // the sheet's melee auto-attack range (886 monster "attack" rows: Range 3)
TelegraphShape Auto(ActionArea? borrowed, bool melee = true) =>
    EnemyAttackArea.Snapshot(EnemyAttackArea.Source(true, null, borrowed), 0f, caster, hb, tgt, melee, autoRange);
// Borrowed area row → the same shape a real skill with that row gets (one path: TelegraphShape.Build).
var autoBreath = Auto(foulBreath);
Check(autoBreath == breath, "borrowed cone = the skill's cone (caster-anchored, aimed at the target, hitbox added)");
Check(Auto(realmShaker) == pbaoe, "borrowed type 5 = caster circle + hitbox");
Check(Auto(silkscreen) == silk, "borrowed rect from the caster toward the target");
Check(Auto(aimedCircle) == fire2, "borrowed aimed circle sits on the target");
Check(Auto(ring) == donut, "borrowed donut on the caster");
// The hit resolves against exactly that area: an ally beside the target inside the cone is struck, one behind the caster is not.
Check(EnemyAttackArea.HitArea(autoBreath) is { } hitArea && hitArea == autoBreath, "hit uses the drawn area");
var allyInside = new Vector3(11, 0, 15);
var allyBehind = new Vector3(10, 0, 7);
Check(autoBreath.Contains(allyInside) && !autoBreath.Contains(allyBehind), "allies in the area are hit, others not");
// An auto-attack never takes the request's skill row; a skill keeps its own row (borrowed ignored).
Check(EnemyAttackArea.Source(true, foulBreath, null) == null, "auto ignores a skill row");
Check(EnemyAttackArea.Source(false, silkscreen, foulBreath) == silkscreen, "skill keeps its own row");
Check(EnemyAttackArea.Source(false, null, foulBreath) == null, "skill without data has no row area");
// A sized single-target skill still becomes a caster circle (ProcessNpcAction's reading).
var sized = EnemyAttackArea.Snapshot(singleRow, 4f, caster, hb, tgt, true, autoRange);
Check(sized.IsArea && !sized.IsSwing && sized.Origin == caster && sized.Radius == 4f, "request radius → caster circle");
// Size limit: what the kit already caps (radius 15, length 20), plus rectangle width 15.
Check(EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.CircleSelf, 5, 15, 0, 90, 0)), "15 m circle kept");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.CircleSelf, 2, 30, 0, 90, 0)), "30 m circle not borrowed");
Check(EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 12, 20, 6, 90, 0)), "20 x 6 line kept (Ultima Blow)");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 12, 20, 40, 90, 0)), "40 m wide sweep (m0934) not borrowed");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 4, 25, 4, 90, 0)), "25 m line not borrowed");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Line, 8, 0, 8, 90, 0)), "charge not borrowed");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.GroundCircle, 7, 5, 0, 90, 0)), "ground circle not borrowed");
Check(!EnemyAttackArea.IsBorrowable(new ActionArea(AoeShape.Cone, 3, 0, 0, 90, 0)), "sizeless cone not borrowed");
Check(Auto(new ActionArea(AoeShape.Line, 12, 20, 40, 90, 0)).IsSwing, "oversized borrowed row: the melee swing");

// ---- Melee swing: an attack with no area sweeps a frontal cone (TelegraphShape.Swing) ----
// Single-target row, family timeline without a row (ActionId 0 → no data), plain auto-attack.
foreach (var (what, borrowed) in new (string, ActionArea?)[] { ("single-target row", singleRow), ("no row", null) })
{
    var sw = Auto(borrowed);
    Check(sw.IsArea && sw.IsSwing && sw.Kind == TelegraphKind.Cone && sw.Origin == caster, $"{what}: frontal cone from the caster");
    Check(MathF.Abs(float.RadiansToDegrees(sw.HalfAngleRad * 2f) - TelegraphShape.SwingAngleDeg) < 1e-3f, $"{what}: 90°");
    Check(MathF.Abs(sw.Radius - (hb + autoRange + 0.5f)) < 1e-5f, $"{what}: hitbox + auto range + a body (4.5 m)");
    Check(EnemyAttackArea.HitArea(sw) == sw, $"{what}: hits everyone in it");
}
var meleeSwing = Auto(null);
// Target 4 m in front (+Z). A companion beside the target (1.5 m to its side) is swept, one behind the enemy is not,
// nor one far beside the enemy (outside the 90° cone), nor one past the reach.
Check(meleeSwing.Contains(tgt), "the target is in its own swing");
var besideTarget = new Vector3(11.5f, 0, 14);
Check(meleeSwing.Contains(besideTarget), "companion beside the target is struck");
Check(!meleeSwing.Contains(new Vector3(10, 0, 8)), "companion behind the enemy is not");
Check(!meleeSwing.Contains(new Vector3(13.5f, 0, 10.5f)), "companion level with the enemy, to its side, is not");
Check(!meleeSwing.Contains(new Vector3(10, 0, 14.6f)), "companion past the reach is not");
// Ranged / magic single-target attacks stay single-target: the circle on the target, the target alone.
foreach (var (what, style, auto) in new[] { ("ranged", NpcAttackStyle.Ranged, NpcAttackStyle.Ranged), ("magic", NpcAttackStyle.Magic, NpcAttackStyle.Melee), ("ranged enemy's auto", NpcAttackStyle.Auto, NpcAttackStyle.Ranged), ("caster's auto", NpcAttackStyle.Auto, NpcAttackStyle.Magic) })
{
    var oneTarget = Auto(null, EnemyAttackArea.IsMeleeSwing(style, auto));
    Check(!oneTarget.IsArea && oneTarget.Kind == TelegraphKind.Circle && oneTarget.Origin == tgt && oneTarget.Radius == EnemyAttackArea.SingleTargetRadius, $"{what}: circle on the target");
    Check(EnemyAttackArea.HitArea(oneTarget) == null, $"{what}: hits the primary only");
}
Check(EnemyAttackArea.IsMeleeSwing(NpcAttackStyle.Melee, NpcAttackStyle.Ranged) && EnemyAttackArea.IsMeleeSwing(NpcAttackStyle.Auto, NpcAttackStyle.Melee) &&
      EnemyAttackArea.IsMeleeSwing(NpcAttackStyle.Auto, NpcAttackStyle.Auto), "melee styles swing");
// A big enemy reaches further from its centre, by its hitbox; a target already further than that is still in it.
var bigSwing = TelegraphShape.Swing(caster, 3f, tgt, autoRange);
Check(bigSwing.Radius == 6.5f, "big enemy: 3 + 3 + 0.5");
var farTarget = new Vector3(10, 0, 16);
Check(TelegraphShape.Swing(caster, 0.5f, farTarget, autoRange).Contains(farTarget), "the swing always reaches the target it was aimed at");

// ---- Strike and guard/dodge decisions use the same area ----
// TelegraphSystem.IsInside is Shape.Contains on the target's position, the same call HitSettlement makes for
// every candidate: the guarded/dodged/hit decision and who is struck cannot disagree.
static string Outcome(TelegraphShape s, Vector3 target, bool guarding)
    => !s.Contains(target) ? "dodged" : guarding ? "guarded" : "hit";
static IEnumerable<string> Struck(TelegraphShape s, (string Name, Vector3 At)[] party, string? exclude)
    => EnemyAttackArea.HitArea(s) is { } area
        ? party.Where(p => p.Name != exclude && area.Contains(p.At)).Select(p => p.Name)
        : party.Take(1).Where(p => p.Name != exclude && s.Contains(p.At)).Select(p => p.Name);
var party = new[] { ("player", tgt), ("beside", besideTarget), ("behind", new Vector3(10, 0, 8)) };
Check(Outcome(meleeSwing, tgt, guarding: false) == "hit" && Struck(meleeSwing, party, null).SequenceEqual(new[] { "player", "beside" }), "swing hits the player and the companion beside");
Check(Outcome(meleeSwing, tgt, guarding: true) == "guarded" && Struck(meleeSwing, party, "player").SequenceEqual(new[] { "beside" }), "guarded: the companion beside is still hit");
var stepped = new Vector3(14.5f, 0, 11);   // the player steps out sideways during the windup
Check(Outcome(meleeSwing, stepped, guarding: true) == "dodged", "stepping out of the drawn swing dodges (guard not needed)");
Check(Outcome(breath, stepped, guarding: false) == "dodged" && Outcome(breath, tgt, false) == "hit", "same rule for a skill cone");
var rangedCircle = Auto(null, melee: false);
Check(Struck(rangedCircle, party, null).SequenceEqual(new[] { "player" }), "ranged single: the target alone");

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

// Second pass: rows rejected only for size or cast length come back cut down to the limits.
MonsterActionCandidate BigRow(uint id, string name, byte castType, float radius, float cast, byte attackType = 1, ushort timeline = 100,
        uint category = 3, bool ally = false, bool dead = false, bool hides = false, float width = 0f, bool hostile = false, float range = 0f)
    => new(id, name, castType, range, radius, width, cast, 40f, category, attackType, hostile, ally, dead, false, timeline, hides);
var huge = BigRow(1, "Release", 2, 60, 5, timeline: 1);
var slow = BigRow(2, "Triple", 13, 60, 12, timeline: 2);
var lane = BigRow(3, "Lane", 4, 50, 8, width: 30, timeline: 3, hostile: true, range: 50);
var selfStrike = BigRow(4, "Coiled Strike", 1, 0, 5, timeline: 4);
var secondPass = new[] { huge, slow, lane, selfStrike };
Check(MonsterKitBuilder.Select(secondPass, 9).Count == 0, "the normal pass rejects them all");
var cut = MonsterKitBuilder.SelectClamped(secondPass, 9).ToDictionary(c => c.ActionId);
Check(cut.Count == 4, "the second pass takes them all");
Check(cut[1].EffectRange == 15 && cut[1].CastSeconds == 5, "circle cut to 15 m");
Check(cut[2].EffectRange == 15 && cut[2].CastSeconds == 6, "cone cut to 15 m, cast to 6 s");
Check(cut[3].EffectRange == 20 && cut[3].XAxisModifier == 15 && cut[3].CastSeconds == 6, "line cut to 20 x 15 m");
Check(!MonsterKitBuilder.IsArea(cut[4]), "a self-targeted single row is a single-target attack");
foreach (var (row, why) in new[]
{
    (BigRow(10, "Telega", 1, 0, 0, attackType: 0), "utility"), (BigRow(11, "", 2, 60, 5), "unnamed"), (BigRow(12, "Heal", 2, 60, 5, ally: true), "ally"),
    (BigRow(13, "Raise", 1, 0, 5, dead: true), "dead target"), (BigRow(14, "Glory Blaze", 2, 60, 5, hides: true), "vanishing timeline"),
    (BigRow(15, "Rush", 8, 60, 5, width: 5), "charge"), (BigRow(16, "Ability", 2, 60, 5, category: 4), "ability"),
})
    Check(!MonsterKitBuilder.IsUsableClamped(row) && (why == "unnamed" || !MonsterKitBuilder.IsMotionUsable(row)), $"never: {why}");
Check(MonsterKitBuilder.SelectClamped(new[] { slow, slow with { ActionId = 5, TimelineId = 9 }, slow with { ActionId = 6, TimelineId = 8 } }, 3).Count == 1, "one copy of one move");
var fans = new[] { ((byte)13, (56, 11), 270f), ((byte)13, (56, 11), 270f), ((byte)3, (56, 11), 90f), ((byte)13, (70, 19), 120f) };
Check(MonsterKitBuilder.SiblingConeAngle(13, (56, 11), fans) == 270f, "angle of the same motion");
Check(MonsterKitBuilder.SiblingConeAngle(13, (56, 12), fans) == null && MonsterKitBuilder.SiblingConeAngle(13, (56, 0), fans) == null, "another motion gives no angle");
Check(MonsterKitBuilder.SiblingConeAngle(13, (56, 11), fans.Append(((byte)13, (56, 11), 180f))) == null, "siblings that disagree give no angle");
// Synthetic ids of motion skills never reach the game, and no game row can be mistaken for one.
Check(MotionAction.Is(MotionAction.Of(3212)) && MotionAction.TimelineOf(MotionAction.Of(3212)) == 3212, "motion id round trip");
Check(MotionAction.ForGame(MotionAction.Of(3212)) == 7 && MotionAction.ForGame(34250) == 34250 && !MotionAction.Is(0) && !MotionAction.Is(50000), "motion id stays inside");


Console.WriteLine($"MonsterSkills: {checks} checks passed.");
