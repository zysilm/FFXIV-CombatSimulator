using CombatSimulator;
using static CombatSimulator.ReplayStep;

int checks = 0;
void Check(bool ok)
{
    if (!ok) throw new Exception($"Failed case {checks + 1}");
    checks++;
}
Check(BattleSceneFilter.Classify("CUT_START_NCUT") == BattleSceneKind.Opening);
Check(BattleSceneFilter.Classify("CUT_SCENE_01") == BattleSceneKind.Candidate);
foreach (var key in new[]{"CUT_END_NCUT","CUT_INSART_NCUT","INIT_POP_BOSS","BGM_BOSSBATTLE"})
    Check(BattleSceneFilter.Classify(key) == BattleSceneKind.None);
foreach (long end in new long[]{2100, 194000})
{
    var q = new QuestBattleFlow(54,0);
    Check(q.Advance(10,0,false,false,true,false) == Wait);
    Check(q.Advance(1600,54,false,true,false,false) == Wait);
    Check(q.Advance(end,0,true,true,false,false) == Wait);
    Check(q.Advance(end+100,0,false,false,false,true) == Wait);
    Check(q.Advance(end+200,0,false,false,true,false) == CloseJournal);
    Check(q.Advance(end+500,0,false,false,true,false) == Wait);
    Check(q.Advance(end+1000,0,false,false,false,true) == Wait);
    Check(q.Advance(end+1500,0,false,false,false,false) == Wait);
    Check(q.Advance(end+2000,0,false,false,false,true) == Wait);
    Check(q.Advance(end+2750,0,false,false,false,true) == Launch);
    Check(q.Advance(end+3000,0,false,false,false,true) == Wait);
}
Check(new QuestBattleFlow(54,0).Advance(12,55,false,true,false,false) == Cancel);
Check(new QuestBattleFlow(54,0).Advance(15000,0,false,false,true,false) == Cancel);
var missing = new QuestBattleFlow(54,0);
missing.Advance(100,54,false,true,false,false);
Check(missing.Advance(110,0,false,false,true,false) == Cancel);
var landing = new LandingRecovery();
foreach (var (marker, floor) in new[] { (6.91537f, 12f), (51.6569f, 55f), (16.4071f, 11f) })
{
    landing = default;
    Check(!landing.Confirm(0, marker, marker, float.NaN));
    Check(!landing.Confirm(150, marker, marker, floor));
    Check(landing.Confirm(300, marker, marker, floor));
    Check(!landing.Confirm(450, marker, floor, floor));
    Check(!landing.Confirm(600, marker, marker, marker + 13));
    Check(!landing.Confirm(750, marker, marker, floor));
    Check(!landing.Confirm(900, marker, marker, floor + 1));
}
Check(QuestRosterMap.Resolve(11, 54)?.Title == "Chasing Shadows");
foreach (var roster in QuestRosterMap.All)
{
    Check(QuestRosterMap.Resolve(roster.Battle, roster.Cut) == roster);
    Check(roster.Enemies.Length > 0 && roster.Enemies.All(e => e.BaseId > 0 && e.NameId > 0));
    Check(QuestRosterMap.All.Where(other => other != roster).All(other =>
        QuestRosterMap.Resolve(roster.Battle, other.Cut) == null));
}
Check(QuestRosterMap.Resolve(11, 55) == null);
Check(QuestRosterMap.Resolve(12, 54) == null);
Check(QuestRosterMap.Resolve(0, 0) == null);
Check(QuestMapAnchors.NoInstanceContent != 0 && unchecked((ushort)QuestMapAnchors.NoInstanceContent) == 0);
Check(QuestMapAnchors.Lookup(155) == (635u, 6842088u));
Check(QuestMapAnchors.Lookup(uint.MaxValue) == default);
foreach (var roster in QuestRosterMap.All)
{
    var (zone, anchor) = QuestMapAnchors.Lookup(roster.Battle);
    bool taskMap = roster.Battle is 51 or 53 or 85 or 105 or 106 or 131 or 149 or 180;
    Check(zone > 0 && zone != 659 && anchor > 0);
    Check(QuestMapAnchors.IsTaskMap(roster.Battle) == taskMap);
}
foreach (var field in FieldBattle.All)
{
    var roster = field.Roster;
    Check(roster.Cut == 0 && roster.Battle == (field.Instance | 0x80000000u));
    Check(QuestRosterMap.Resolve(roster.Battle, 0) == roster);
    Check(QuestRosterMap.Resolve(roster.Battle, 1445) == null);
    Check(DutyBattle.Find(roster.Battle) == null && FieldBattle.Find(roster.Battle) == field);
    Check(field.Field != field.EventZone && field.Anchor != 0 && roster.Enemies.Length > 0);
}
Check(DutyBattle.Find(0x80000000u | 100) is { Zone: 1242, Anchor: 0, LayoutPoint: { Y: -87.9f } });
Check(DutyBattle.All.Count(d => d.Dungeon) == 103);
Check(DutyBattle.All.Count(d => !d.Dungeon) == 104);
Check(QuestRosterMap.Profiles.Select(p => p.Battle).Distinct().Count() == QuestRosterMap.Profiles.Length);
Check(DutyBattle.All.Select(d => d.Cut).Distinct().Count() == DutyBattle.All.Length);
Check(DutyBattle.All.Select(d => d.Journal).Distinct().Count() == DutyBattle.All.Length);
Check(DutyBattle.All.Count(d => d.LandingY.HasValue) == 20);
Check(DutyBattle.Find(0x80000000u | 97)?.LandingY == 12f);
Check(DutyBattle.Find(0x80000000u | 83)?.LandingY == 55.25f);
foreach (var duty in DutyBattle.All)
{
    Check((duty with { Anchor = 0 }).LandingY == null);
    Check(duty.Key != duty.Instance && DutyBattle.Find(duty.Key) == duty);
    Check(QuestRosterMap.Resolve(duty.Key, duty.Cut)?.Enemies == duty.Bosses);
    Check(QuestRosterMap.Resolve(duty.Key, duty.Cut + 1) == null);
    Check(duty.Zone > 0 && (duty.Anchor > 0) != duty.LayoutPoint.HasValue);
    Check(duty.Bosses.Length > 0 && duty.Bosses.All(a => a.Boss && a.NameId > 0 && a.BaseId > 0));
}
Console.WriteLine($"Passed {checks} quest battle checks.");
