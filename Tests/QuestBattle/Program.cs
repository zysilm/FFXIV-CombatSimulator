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
    // Another entry's scene never resolves this one (zero is direct launch, not a scene).
    Check(QuestRosterMap.All.Where(other => other != roster && other.Cut != 0).All(other =>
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
    Check(field.Quest != 0 && roster.Enemies.Length > 0);
    Check(field.Point is { } p ? field.Field == 0 && field.Anchor == 0 && float.IsFinite(p.X + p.Y + p.Z)
        : field.Field != field.EventZone && field.Anchor != 0);
}
Check(FieldBattle.All.Length == 2 + QuestBattleCatalog.SoloDuties.Length);
Check(FieldBattle.All.Select(f => f.Quest).Distinct().Count() == FieldBattle.All.Length);
Check(FieldBattle.Find(0x80000000u | 5009) is { EventZone: 708, Quest: 68098, Point: not null } deck &&
    deck.Roster.Enemies.Select(e => e.BaseId).SequenceEqual(new uint[] { 7144, 7145, 7146, 7149 }) &&
    deck.Roster.Allies.Single().BaseId == 7148);
Check(QuestBattleCatalog.Anchors.Count + QuestBattleCatalog.Rosters.Count(r => QuestMapAnchors.EventOnly(r.Battle) != null) == QuestBattleCatalog.Rosters.Length);
foreach (var roster in QuestBattleCatalog.Rosters)
{
    Check(roster.Battle is > 0 and < 5000 && QuestRosterMap.All.All(r => r.Battle != roster.Battle));
    Check(QuestRosterMap.Resolve(roster.Battle, roster.Cut) == roster);
    Check(roster.Cut == 0 || QuestRosterMap.Resolve(roster.Battle, 0) == null);
    var (zone, anchor) = QuestMapAnchors.Lookup(roster.Battle);
    // An event map without a Level row and without a field map of its background has its own point instead of an anchor.
    if (QuestMapAnchors.EventOnly(roster.Battle) is { } only)
        Check(zone == 0 && anchor == 0 && !QuestBattleCatalog.Anchors.ContainsKey(roster.Battle) && QuestBattleCatalog.IsTaskMap(roster.Battle) &&
            only.Zone > 0 && float.IsFinite(only.Point.X + only.Point.Y + only.Point.Z));
    else
        Check(zone > 0 && anchor > 0 && QuestBattleCatalog.Anchors[roster.Battle] == (zone, anchor));
    Check(QuestMapAnchors.IsTaskMap(roster.Battle) == QuestBattleCatalog.IsTaskMap(roster.Battle));
    Check(roster.Enemies.Length is > 0 and <= 5 && roster.Allies.Length <= 4 &&
        roster.Enemies.Concat(roster.Allies).All(a => a.BaseId > 0 && a.NameId > 0 && a.Name.Length > 0));
}
Check(QuestRosterMap.All.All(r => !QuestBattleCatalog.IsTaskMap(r.Battle)));
Check(QuestRosterMap.Profiles.Select(p => p.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count() >=
    QuestRosterMap.Profiles.Length - 3);
// Earlier fights of a main entry (quest battle or solo duty): own keys, and a scene of their own at most;
// the main entries' own links stand.
Check(PreBattle.All.Where(p => DutyBattle.Find(p.Battle) == null).Select(p => p.Key).SequenceEqual(new uint[] { 65691, 131227, 196763, 262299, 65727, 131263,
    2147554225, 2147619761, 2147685297, 2147750833, 2147816369, 2147881905, 2147947441, 2148012977, 2148078513,
    2147554210, 2147554228, 2147619764, 65686, 131222, 65696, 65597, 65572, 65717,
    65548, 65574, 65601, 65643, 65703, 2147554192, 2147619728, 2147554249, 65694, 2147554185, 2147554259 }));
foreach (var pre in PreBattle.All)
{
    // A duty's room number is in bits 16-23 of its key, so its earlier fights count from bit 24.
    Check(pre.Key == pre.Battle + pre.Number * (DutyBattle.Find(pre.Battle) != null ? 16777216u : 65536u) && (pre.Battle >= 0x80000000u) == (pre.Key >= 0x80000000u));
    Check(PreBattle.Find(pre.Key) == pre && PreBattle.QuestBattleOf(pre.Key) == pre.Battle && pre.Main.Battle == pre.Battle);
    Check(pre.Roster.Cut == pre.Cut && (pre.Cut == 0 || QuestRosterMap.Profiles.Count(r => r.Cut == pre.Cut) == 1));
    Check(DutyBattle.Find(pre.Key) == null && FieldBattle.Find(pre.Key) == null && QuestMapAnchors.Lookup(pre.Key) == default);
    Check(QuestRosterMap.Resolve(pre.Key, pre.Cut)?.Enemies == pre.Enemies && pre.Enemies.Length is > 0 and <= 6 && pre.Allies.Length <= 4);
    Check(QuestRosterMap.Resolve(pre.Key, pre.Cut + 1) == null && (pre.Cut == 0 || QuestRosterMap.Resolve(pre.Key, 0) == null));
    Check(QuestRosterMap.Profiles.Where(r => r.Cut != 0 && r.Cut != pre.Cut).All(r => r.Battle != pre.Key && QuestRosterMap.Resolve(pre.Key, r.Cut) == null));
}
// Earlier fights of duties: stable keys (never renumber), room and Pre number both readable, the main entry's own key unchanged,
// and no Pre of one room can be a key of another room, a final boss or a Pre of another duty.
var dutyPres = PreBattle.All.Where(p => DutyBattle.Find(p.Battle) != null).ToArray();
// How many earlier fights each duty (instance, room) has; the numbers run 1, 2, ... (checked below), the keys are main key + Number << 24.
var preCounts = new Dictionary<(uint Instance, uint Room), int>
{
    [(77, 2)] = 2, [(21, 0)] = 1, [(40, 0)] = 1, [(43, 0)] = 1, [(45, 0)] = 1,
    [(20013, 0)] = 3, [(20048, 0)] = 1, [(20055, 0)] = 3, [(20062, 0)] = 1, [(20041, 0)] = 1, [(20079, 0)] = 1, [(20033, 0)] = 2, [(20108, 0)] = 1,
    [(20036, 0)] = 1, [(20067, 0)] = 3, [(20059, 0)] = 1,
    [(30006, 0)] = 1, [(30010, 0)] = 1, [(30019, 0)] = 1, [(30021, 0)] = 1, [(30031, 0)] = 3, [(30033, 0)] = 3, [(30070, 0)] = 1, [(30077, 0)] = 1,
    [(30047, 0)] = 1, [(30105, 0)] = 1, [(30163, 0)] = 1,
};
Check(dutyPres.Length == preCounts.Values.Sum() && dutyPres.Length == 39 && dutyPres.GroupBy(p => p.Battle).ToDictionary(g => g.Key, g => g.Count())
    .OrderBy(k => k.Key).SequenceEqual(preCounts.ToDictionary(k => DutyBattle.KeyOf(k.Key.Instance, k.Key.Room), k => k.Value).OrderBy(k => k.Key)));
Check(dutyPres.Select(p => p.Key).Take(2).SequenceEqual(new uint[] { 2164392013, 2181169229 }) && dutyPres.Select(p => p.Key).Distinct().Count() == dutyPres.Length);
Check(DutyBattle.KeyOf(77, 2) == 2147614797 && DutyBattle.Find(2147614797)!.Roster.Title == "Paglth'an - Boss 2: magitek core");
Check(dutyPres.All(p => p.Number is >= 1 and <= 127 && ((p.Key >> 24) & 0x7F) == p.Number && (p.Key & 0xFFFFFF) == (p.Battle & 0xFFFFFF) &&
    DutyBattle.Find(p.Key) == null && !DutyBattle.All.Concat(DutyBattle.Intermediate).Any(d => d.Key == p.Key)));
Check(dutyPres.GroupBy(p => p.Battle).All(g => g.Select(p => p.Number).Order().SequenceEqual(Enumerable.Range(1, g.Count()).Select(n => (uint)n))));
Check(dutyPres.All(p => p.Roster.Title.StartsWith(DutyBattle.Find(p.Battle)!.PreBase + " - Pre " + p.Number + ": ") && p.Roster.Cut == 0 && p.Cut == 0 &&
    p.Music == null && p.Allies.Length == 0 && p.Enemies.Length is > 0 and <= 6 && QuestRosterMap.Profiles.Contains(p.Roster)));
Check(dutyPres[0].Roster.Title == "Paglth'an - Boss 2 - Pre 1: telotek predators and tempered imperials" && dutyPres[0].Main == DutyBattle.Find(dutyPres[0].Battle)!.Roster);
// Every battle key is its own: quest battles, solo duties, duties, their rooms and the earlier fights.
var allKeys = QuestRosterMap.Mains.Select(r => r.Battle)
    .Concat(DutyBattle.All.Select(d => d.Key)).Concat(DutyBattle.Intermediate.Select(d => d.Key)).Concat(PreBattle.All.Select(p => p.Key)).ToArray();
Check(allKeys.Distinct().Count() == allKeys.Length);
Check(QuestRosterMap.Profiles.Select(p => (p.Battle, p.Cut)).Distinct().Count() == QuestRosterMap.Profiles.Length);
Check(QuestRosterMap.Mains.All(m => PreBattle.Find(m.Battle) == null && PreBattle.QuestBattleOf(m.Battle) == m.Battle));
// A Pre of a solo duty: the duty's key plus the number, the duty's own roster as main.
var fadedMemories = PreBattle.Find((0x80000000u | 5041) + (3u << 16))!;
Check(fadedMemories is { Battle: 0x80000000u | 5041, Cut: 0 } && fadedMemories.Main == FieldBattle.Find(0x80000000u | 5041)!.Roster &&
    fadedMemories.Roster.Title == "Faded Memories - Pre 3: Crystal Braves" && PreBattle.QuestBattleOf(fadedMemories.Key) == (0x80000000u | 5041));
Check(PreBattle.All.Count(p => p.Battle == (0x80000000u | 5041)) == 9 && PreBattle.All.Single(p => p.Battle == (0x80000000u | 5026)).Allies.Length == 0);
// The stages of Faded Memories follow the duty's order; the texts of the old numbers moved with them.
Check(PreBattle.All.Where(p => p.Battle == (0x80000000u | 5041)).Select(p => p.Number).SequenceEqual(Enumerable.Range(1, 9).Select(n => (uint)n)) &&
    PreBattle.Find(2147881905)!.Who == "Nidhogg" && PreBattle.Find(2147619761)!.Who == "Gaius and tribunes");
// Quest battles whose earlier fight took the old content: the Pre starts at the old scene, the main entry at the next.
foreach (var (battle, pre, next) in new (uint, uint, uint)[] { (12, 58, 59), (38, 194, 195), (65, 258, 259) })
    Check(PreBattle.Find(battle + 65536) is { Cut: var cut } && cut == pre && QuestRosterMap.Resolve(battle, next) != null &&
        QuestRosterMap.Resolve(battle, pre) == null && QuestMapAnchors.Landing(battle) != null);
Check(PreBattle.Find(12 + 65536)!.Music == PreBattle.NormalTrack && PreBattle.Find(38 + 65536)!.Music == PreBattle.NormalTrack);
Check(QuestRosterMap.Resolve(5008 | 0x80000000u, 0) is { Enemies: [{ BaseId: 6970 }, ..] } && QuestMapAnchors.Landing(107) != null &&
    QuestRosterMap.Resolve(107, 0) is { Enemies: [{ BaseId: 4151 }, ..] });
// A Pre with a scene of its own: the journal scene starts it, the next scene starts the quest battle.
Check(PreBattle.Find(36 + 65536) is { Cut: 208, Music: PreBattle.NormalTrack } feint && feint.Roster.Title == "Feint and Strike - Pre 1: Baenryss");
Check(PreBattle.Find(181 + 65536) is { Cut: 1676 });
Check(QuestRosterMap.Resolve(36 + 65536, 208) == PreBattle.Find(36 + 65536)!.Roster && QuestRosterMap.Resolve(36, 208) == null &&
    QuestRosterMap.Resolve(36, 209) is { Enemies: [{ BaseId: 918 }, { BaseId: 917 }] } && QuestRosterMap.Resolve(36 + 65536, 209) == null);
Check(QuestRosterMap.Resolve(181, 1677) is { Title: "Hope on the Waves" } && QuestRosterMap.Resolve(181, 1676) == null &&
    QuestRosterMap.Resolve(181 + 65536, 1676) != null);
// Scenes that play after the fight, or lead elsewhere, no longer start it; the entries stay.
foreach (var battle in new uint[] { 63, 104, 106, 163 })
    Check(QuestRosterMap.Resolve(battle, 0) is { Cut: 0 } && QuestRosterMap.Profiles.Count(r => r.Battle == battle) == 1);
// A fight's own place beats its anchor's row where one is given.
Check(QuestMapAnchors.Landing(150) is { } quire && quire.Y < -290f && QuestMapAnchors.Landing(11) == null);
Check(PreBattle.Find(155) == null && PreBattle.QuestBattleOf(155) == 155 && PreBattle.QuestBattleOf(0x80000000u | 100) == (0x80000000u | 100));
Check(QuestRosterMap.Profiles.Where(r => r.Cut == 1394).Single().Battle == 155 && QuestRosterMap.Profiles.Where(r => r.Cut == 2041).Single().Battle == 191);
Check(QuestRosterMap.Resolve(155, 1394) is { Title: "In Crimson It Began", Enemies: [{ BaseId: 7332 }], Allies.Length: 0 });
Check(QuestRosterMap.Resolve(191, 2041) is { Title: "A Feast of Lies", Enemies: [{ BaseId: 10586 }], Allies.Length: 3 });
Check(DutyBattle.Find(0x80000000u | 100) is { Zone: 1242, Anchor: 0, LayoutPoint: { Y: -87.9f } });
// The battles added from the missing-quest list: eleven quest battles and solo duties of their own, three earlier fights.
// A scene that only the quest plays (never its battle) does not start a battle, as with 150 and 160.
foreach (var battle in new uint[] { 62, 158, 159, 178, 186, 192 })
    Check(QuestRosterMap.Resolve(battle, 0) is { Cut: 0 } && QuestBattleCatalog.Anchors.ContainsKey(battle) &&
        QuestMapAnchors.Landing(battle) is { } spot && float.IsFinite(spot.X + spot.Y + spot.Z));
foreach (var instance in new uint[] { 5001, 5003, 5017, 5024, 5032, 5038, 5042, 5046, 5047, 5063, 5068, 5075 })
    Check(FieldBattle.Find(0x80000000u | instance) is { Point: { } point, Field: 0, Anchor: 0 } field && float.IsFinite(point.X + point.Y + point.Z) &&
        field.Roster is { Cut: 0 } && field.Roster.Enemies.Any(e => e.Boss) && QuestRosterMap.Resolve(field.Roster.Battle, 0) == field.Roster);
// The three that start at an NPC of the open-world map: the event map is named with the NPC's object.
Check(QuestMapAnchors.FieldAnchored(159) == (670u, 1020503u) && QuestMapAnchors.FieldAnchored(178) == (634u, 1024989u) &&
    QuestMapAnchors.FieldAnchored(163) == (685u, 1020056u) && QuestMapAnchors.FieldAnchored(62) == null &&
    QuestMapAnchors.Lookup(159) == (612u, 6829584u) && QuestMapAnchors.Lookup(178) == (614u, 7226598u));
Check(PreBattle.Find(158 + 65536) is { Number: 1, Cut: 0, Music: null } saltery && saltery.Roster.Title == "The Key to Victory - Pre 1: Saltery ambush" &&
    PreBattle.Find((0x80000000u | 5001) + 65536) is { Leads: 2 } melee && melee.Allies.All(a => a.Name != "Hilda") &&
    PreBattle.Find((0x80000000u | 5075) + 65536) is { Cut: 0 } otis && otis.Enemies[0].BaseId == 17218 && otis.Main == FieldBattle.Find(0x80000000u | 5075)!.Roster);
// The disciple, role and side quest battles: quest battles by key, solo duties by instance.
var questList = new uint[] { 13, 19, 50, 54, 83, 153, 154, 156, 161, 164, 165, 166, 169, 170, 176, 182, 183, 187, 189, 190, 193, 194, 196 };
var soloList = new uint[] { 5007, 5012, 5014, 5016, 5018, 5019, 5020, 5027, 5029, 5030, 5033, 5034, 5036, 5066, 5078, 5082 };
foreach (var battle in questList)
{
    Check(QuestRosterMap.Resolve(battle, 0) is { Cut: 0 } roster && QuestBattleCatalog.Rosters.Contains(roster) && roster.Enemies.Length is > 0 and <= 5 && roster.Allies.Length <= 4);
    Check(QuestMapAnchors.Lookup(battle) != default || QuestMapAnchors.EventOnly(battle) != null);
}
foreach (var instance in soloList)
    Check(FieldBattle.Find(0x80000000u | instance) is { } field && field.Roster is { Cut: 0 } && field.Roster.Enemies.Length is > 0 and <= 5 && field.Roster.Allies.Length <= 4 &&
        field.Roster.Enemies.Any(e => e.Boss) && field.Quest != 0 && (field.Point != null ? field.Field == 0 && float.IsFinite(field.Point.Value.X + field.Point.Value.Y + field.Point.Value.Z)
            : field.Field != 0 && field.Anchor != 0 && QuestMapAnchors.Landing(field.Roster.Battle) is { } arena && float.IsFinite(arena.X + arena.Y + arena.Z)));
// Four quest battle rows name no quest: the override table is the one place that says which quest each stands for.
Check(QuestCategory.QuestOverrides.OrderBy(o => o.Key).SequenceEqual(new KeyValuePair<uint, uint>[] { new(13, 69398), new(19, 65797), new(50, 65992), new(54, 65627) }));
Check(QuestCategory.QuestOfRow(13, 854246) == 69398 && QuestCategory.QuestOfRow(54, 852182) == 65627 && QuestCategory.QuestOfRow(14, 12345) == 12345);
// Event maps with neither a Level row nor a field map of their background: the map and the point are listed.
Check(new uint[] { 166, 170, 176 }.All(b => QuestMapAnchors.EventOnly(b) is { Zone: > 0 } && QuestMapAnchors.IsTaskMap(b) && QuestMapAnchors.Lookup(b) == default) &&
    QuestMapAnchors.EventOnly(183) == null && QuestMapAnchors.EventOnly(62) == null);
// Battles that start at an NPC or object of the open-world map: the event map is named with that object.
Check(new[] { (154u, 664u), (156u, 667u), (164u, 675u), (169u, 678u), (182u, 760u), (187u, 869u), (190u, 872u), (193u, 865u), (194u, 866u), (196u, 871u) }
    .All(p => QuestMapAnchors.FieldAnchored(p.Item1) is { } npc && npc.EventZone == p.Item2 && npc.Object > 1000000 && QuestMapAnchors.Lookup(p.Item1).Zone > 0));
// A name pair the snapshot lacks, proved by the quest battle script (The Power to Protect).
Check(CombatSimulator.Npcs.BattleNpcNameResolver.ProvenPairs.Contains((7115u, 6299u)) && QuestBattleCatalog.Rosters.Single(r => r.Battle == 153).Enemies[0] is { BaseId: 7115, NameId: 6299 });
// The dungeons, trials and raids; the Carnivale, Save the Queen and Variant dungeon lists are checked in FieldDuties.cs.
var classic = DutyBattle.All.Where(d => d.Type is DutyType.Dungeon or DutyType.Trial or DutyType.Raid).ToArray();
Check(DutyBattle.All.Length == classic.Length + FieldDuties.Stages + FieldDuties.Queen + FieldDuties.Variants);
Check(DutyBattle.All.Count(d => d.Dungeon) == 103);
Check(DutyBattle.All.Count(d => d.Type == DutyType.Trial) == 104);
Check(DutyBattle.All.Count(d => d.Type == DutyType.Raid) == 71 + 19);
Check(classic.All(d => d.Kind == d.Type switch { DutyType.Dungeon => "Dungeon", DutyType.Trial => "Trial", _ => "Raid" }));
// The kind no longer follows the instance range: every raid is a 30000 row, every earlier entry keeps its kind.
Check(classic.All(d => d.Type == (d.Instance < 20000 ? DutyType.Dungeon : d.Instance < 30000 || d.Instance == 64013 ? DutyType.Trial : DutyType.Raid)));
Check(QuestRosterMap.Profiles.Select(p => p.Battle).Distinct().Count() == QuestRosterMap.Profiles.Length);
// Two raid turns have no opening scene and no journal row in the instance data: zero, so only the others are compared.
Check(classic.Count(d => d.Cut == 0) == 2 && classic.Count(d => d.Journal == 0) == 2 &&
    classic.Where(d => d.Cut == 0).Select(d => d.Instance).OrderBy(i => i).SequenceEqual(new uint[] { 30005, 30008 }));
Check(classic.Where(d => d.Cut != 0).Select(d => d.Cut).Distinct().Count() == classic.Length - 2);
Check(classic.Where(d => d.Journal != 0).Select(d => d.Journal).Distinct().Count() == classic.Length - 2);
Check(DutyBattle.All.Count(d => d.LandingY.HasValue) == 21);
Check(DutyBattle.Find(0x80000000u | 95)?.LandingY == -474f);
Check(DutyBattle.Find(0x80000000u | 97)?.LandingY == 12f);
Check(DutyBattle.Find(0x80000000u | 83)?.LandingY == 55.25f);
foreach (var duty in classic)
{
    Check((duty with { Anchor = 0 }).LandingY == null);
    Check(duty.Key != duty.Instance && DutyBattle.Find(duty.Key) == duty);
    Check(QuestRosterMap.Resolve(duty.Key, duty.Cut)?.Enemies == duty.Bosses);
    Check(QuestRosterMap.Resolve(duty.Key, duty.Cut + 1) == null);
    Check(duty.Zone > 0 && (duty.Anchor > 0) != duty.LayoutPoint.HasValue);
    // Waves without a single boss (Binding Coil Turn 4, the Cuff of the Father) mark their largest enemy; the other enemies are not bosses.
    Check(duty.Bosses.Length > 0 && duty.Bosses.Any(a => a.Boss) && duty.Bosses.All(a => a.NameId > 0 && a.BaseId > 0));
    Check(duty.Bosses.All(a => a.Boss) || duty.Bosses[0].Boss && duty.Instance is 30005 or 30022 or 30135);
}
Check(DutyBattle.Intermediate.Length == 229 + 22 + FieldDuties.VariantRooms);
Check(DutyBattle.Intermediate.Count(d => d.Dungeon) == 204 && DutyBattle.Intermediate.Count(d => d.Type == DutyType.Raid) == 25 + 22);
Check(DutyBattle.Intermediate.Select(d => d.Instance).Distinct().Count() == 111 + 7 + 4);
Check(DutyBattle.Intermediate.Select(d => d.Key).Distinct().Count() == DutyBattle.Intermediate.Length);
Check(DutyBattle.Intermediate.All(d => DutyBattle.HasRooms(d.Instance)) && !DutyBattle.HasRooms(68) && DutyBattle.HasRooms(30058));
foreach (var room in DutyBattle.Intermediate.Where(d => d.Type is DutyType.Dungeon or DutyType.Trial or DutyType.Raid))
{
    var opening = DutyBattle.All.Single(d => d.Instance == room.Instance);
    Check(room.Type == opening.Type && room.Type != DutyType.Trial && room.RoomNumber is >= 1 and <= 4 && (room.RoomNumber < 4 || room.Instance == 30047) && room.Zone == opening.Zone);
    Check(room.Cut == opening.Cut && room.Journal == opening.Journal);
    Check(DutyBattle.Find(room.Key) == room && DutyBattle.Find(opening.Key) == opening);
    Check(room.Anchor == 0 && room.LandingY == null && room.LayoutPoint is { } p && float.IsFinite(p.X + p.Y + p.Z));
    Check(QuestRosterMap.Resolve(room.Key, 0)?.Enemies == room.Bosses);
    Check(QuestRosterMap.Resolve(room.Key, opening.Cut) == null);
    Check(room.Bosses.Length > 0 && room.Bosses.All(a => a.Boss && a.NameId > 0 && a.BaseId > 0));
}
Check(DutyBattle.Intermediate.Single(d => d.Instance == 100 && d.RoomNumber == 2).Bosses.Single().BaseId == 17994);
Check(DutyBattle.Intermediate.Single(d => d.Instance == 71 && d.RoomNumber == 1).Bosses.Length == 2);
Check(DutyBattle.Intermediate.All(d => DutyBattle.HasRooms(d.Instance)) && DutyBattle.HasRooms(36004) && !DutyBattle.HasRooms(35001));
FieldDuties.CheckCatalogue(Check);
Console.WriteLine($"Passed {checks} quest battle checks.");
GameData.Run();
