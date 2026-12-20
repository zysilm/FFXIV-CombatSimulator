using System;
using System.Linq;
using System.Numerics;

namespace CombatSimulator;

// An embedded actor may remain at the marker height indefinitely. Require two
// consistent floor measurements before moving, then let normal landing checks resume.
internal struct LandingRecovery
{
    private float candidate;
    private long observed;
    private bool pending;

    internal bool Confirm(long now, float markerY, float playerY, float floorY)
    {
        if (!float.IsFinite(floorY) || !float.IsFinite(playerY) || !float.IsFinite(markerY) ||
            Math.Abs(floorY - markerY) > 12 || Math.Abs(playerY - floorY) <= 1.5f)
        {
            pending = false;
            return false;
        }
        if (!pending || now - observed > 600 || Math.Abs(candidate - floorY) > .1f)
        {
            candidate = floorY;
            observed = now;
            pending = true;
            return false;
        }
        return now - observed >= 150;
    }
}

internal enum BattleSceneKind { None, Candidate, Opening }

internal static class BattleSceneFilter
{
    internal static BattleSceneKind Classify(string key)
    {
        if (key == "CUT_START_NCUT") return BattleSceneKind.Opening;
        if (key.StartsWith("CUT_SCENE_", StringComparison.Ordinal) ||
            key.StartsWith("NCUT_", StringComparison.Ordinal) ||
            key.StartsWith("CUT_CLSTHM", StringComparison.Ordinal))
            return BattleSceneKind.Candidate;
        return BattleSceneKind.None;
    }
}

internal sealed record QuestActor(uint BaseId, uint NameId, string Name, bool Boss = false);
internal sealed record QuestRoster(uint Battle, uint Cut, string Title, QuestActor[] Enemies, QuestActor[] Allies);

// Type 7 duties have no opening in InstanceContent. Cut zero is for direct launch only.
// Field anchors are quest staging points, not exact instance spawn coordinates.
// Quest is the row whose script starts the duty. Point replaces Field and Anchor
// when the duty map has no open-world twin.
internal sealed record FieldBattle(uint Instance, uint EventZone, uint Field, uint Anchor, QuestRoster Roster,
    uint Quest = 0, Vector3? Point = null)
{
    internal static readonly FieldBattle[] All =
    [
        new(5008, 688, 622, 6789080, new(0x80000000u | 5008, 0, "Naadam",
            [new(6970, 5576, "Grynewaht", true), new(6971, 5562, "armored weapon"), new(6972, 6170, "Doman hoplomachus"),
             new(6973, 6208, "Doman eques"), new(6974, 6172, "Doman signifer")],
            [new(6957, 6148, "Hien"), new(6955, 6146, "Lyse"), new(6977, 6153, "Magnai the Older"),
             new(6978, 6152, "Sadu Heavensflame")]), 68051),
        new(5026, 797, 622, 7587550, new(0x80000000u | 5026, 0, "The Will of the Moon",
            [new(9377, 6153, "Magnai the Older", true), new(9378, 7716, "Daidukul the Mirthful")],
            [new(9379, 6148, "Hien")]), 68683),
        .. QuestBattleCatalog.SoloDuties
    ];

    internal static FieldBattle? Find(uint key) => Array.Find(All, f => f.Roster.Battle == key);
}

// An earlier fight of a battle, listed before it as "<title> - Pre N: <who>". The battle is any main entry:
// a quest battle or a solo duty. It shares that battle's maps, weather and music; only the place and the
// characters are its own. Key = main key + Number * 65536; for a duty (dungeon, trial, raid, boss room, variant,
// Save the Queen) Number * 16777216, because bits 16-23 of a duty key are its room number. A solo duty's key
// carries the high bit, so the kinds never meet. Cut is the journal scene that starts this fight, zero when none does; the main
// entry then keeps the scene after it. Who is the English label; other languages name the Leads.
// Music is the QuestBattle script key of the fight's own track, null for the main entry's; NormalTrack
// skips the scripted tracks and plays the map's ordinary battle music.
internal sealed record PreBattle(uint Battle, uint Number, string Who, Vector3 Point,
    QuestActor[] Enemies, QuestActor[] Allies, int Leads = 1, string? Music = null, uint Cut = 0)
{
    internal const string NormalTrack = "";
    internal uint Key => Battle + (Number << (DutyBattle.Find(Battle) != null ? 24 : 16));
    internal QuestRoster Main => Array.Find(QuestRosterMap.Mains, r => r.Battle == Battle) ?? DutyBattle.Find(Battle)!.Roster;
    // What the title starts with: a boss room is named without its boss ("Paglth'an - Boss 2 - Pre 1: ...").
    internal string Base => DutyBattle.Find(Battle)?.PreBase ?? Main.Title;
    internal QuestRoster Roster => new(Key, Cut, $"{Base} - Pre {Number}: {Who}", Enemies, Allies);

    private static readonly QuestActor[] RhalgrAllies =
        [new(7320, 4130, "Alphinaud"), new(7322, 5239, "Alisaie"), new(7324, 4740, "Pipin of the Steel Heart"), new(7323, 4846, "Krile")];

    // Earlier fights of dungeons, trials, raids and their boss rooms: the waves of an encounter whose enemies change.
    // Battle is DutyBattle.KeyOf(instance, room), room 0 for the final boss; Number counts 1, 2, ... in the order fought.
    // One comment per duty names the source; the main entry's own story is the Pre's story.
    private static readonly PreBattle[] Duties =
    [
        // Paglth'an, Boss 2 (the magitek core). The party fights the waves on the ground of the arena (the layer's PopRange
        // 8638219, floor y -25) and is thrown back out at half health for the second wave (consolegameswiki). The base block
        // 12716-12722 is the duty's own; the numbers of enemies are the first spawn of each wave in the guide.
        new(DutyBattle.KeyOf(77, 2), 1, "telotek predators and tempered imperials", new(-175f, -25f, 43f),
            [new(12719, 10070, "telotek predator"), new(12717, 10068, "tempered imperial"), new(12719, 10070, "telotek predator"),
             new(12717, 10068, "tempered imperial"), new(12717, 10068, "tempered imperial")],
            [], Leads: 2),
        new(DutyBattle.KeyOf(77, 2), 2, "Mark II telotek colossus and sky armors", new(-175f, -25f, 43f),
            [new(12718, 10069, "Mark II telotek colossus"), new(12720, 10071, "telotek sky armor"), new(12720, 10071, "telotek sky armor"),
             new(12717, 10068, "tempered imperial"), new(12717, 10068, "tempered imperial"), new(12717, 10068, "tempered imperial")],
            [], Leads: 2),
        // Halatali (Hard): the four hunters fight first, Mumuepo and Narasimha stay the main fight (consolegameswiki; BNpcLinkNoGubal pairs 2607/2604/2605/2606). The arena is the main entry's.
        new(DutyBattle.KeyOf(21), 1, "the four hunters", new(-257.87f, 19.07f, 18.29f),
            [new(2725, 2607, "Silent Moss the Solemn", true), new(2721, 2604, "Franz the Fair", true), new(2722, 2605, "Langloisiert the Lionheart", true),
             new(2723, 2606, "U'linbho the Sand Devil", true)],
            [], Leads: 4),
        // Pharos Sirius (Hard): Progenitrix dies before Progenitor spawns (consolegameswiki; bases 5191 and 5192 are neighbours). Same arena.
        new(DutyBattle.KeyOf(40), 1, "Progenitrix", new(-95.43f, -5.5f, -291.25f),
            [new(5191, 4575, "Progenitrix", true)],
            [], Leads: 1),
        // the Antitower: Calcabrina starts as three Calca and three Brina dolls (consolegameswiki; bases 5379 and 5380 follow Calcabrina). Same arena.
        new(DutyBattle.KeyOf(43), 1, "Calca and Brina", new(232.04f, -9.5f, -182.01f),
            [new(5379, 4811, "Calca"), new(5380, 4812, "Brina"), new(5379, 4811, "Calca"),
             new(5380, 4812, "Brina"), new(5379, 4811, "Calca"), new(5380, 4812, "Brina")],
            [], Leads: 2),
        // Hullbreaker Isle (Hard): Slafyrsyn is the first form of the last boss (consolegameswiki; bases 5702 and 5703 are neighbours). Same arena.
        new(DutyBattle.KeyOf(45), 1, "Slafyrsyn", new(-353.62f, 7.86f, 57.63f),
            [new(5702, 4913, "Grand Storm Marshal Slafyrsyn", true)],
            [], Leads: 1),
        // Ultima's Bane: Garuda, Titan and Ifrit come before the Weapon (consolegameswiki; bases 2320-2322). The trial is one 25 m cylinder (planmap LVD_maprange_01), so all stand on the main entry's point.
        new(DutyBattle.KeyOf(20013), 1, "Ultima Garuda", new(0f, 0f, 0f),
            [new(2322, 2141, "Ultima Garuda", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(20013), 2, "Ultima Titan", new(0f, 0f, 0f),
            [new(2321, 2140, "Ultima Titan", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(20013), 3, "Ultima Ifrit", new(0f, 0f, 0f),
            [new(2320, 2139, "Ultima Ifrit", true)],
            [], Leads: 1),
        // Emanation: two dreaming kshatriya guard Lakshmi (consolegameswiki). The navmesh floor is at y -50 (collision files lack it), the main marker hangs 0.8 m above.
        new(DutyBattle.KeyOf(20048), 1, "dreaming kshatriya", new(-0.03f, -50f, 0.1f),
            [new(7312, 6386, "dreaming kshatriya", true), new(7312, 6386, "dreaming kshatriya", true)],
            [], Leads: 1),
        // Castrum Fluminis: the specters of the Matriarch and Patriarch, then of Asahi and Zenos, come while Tsukuyomi is away (consolegameswiki; bases 8759-8762). The Homeland and Empire waves are left out.
        new(DutyBattle.KeyOf(20055), 1, "Matriarch and Patriarch", new(100f, 0f, 100f),
            [new(8760, 7228, "specter of the Matriarch", true), new(8759, 7227, "specter of the Patriarch", true)],
            [], Leads: 2),
        new(DutyBattle.KeyOf(20055), 2, "Asahi", new(100f, 0f, 100f),
            [new(8761, 7476, "specter of Asahi", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(20055), 3, "Zenos", new(100f, 0f, 100f),
            [new(8762, 7537, "specter of Zenos", true)],
            [], Leads: 1),
        // the Dancing Plague: Titania is immune and gone from 50%: the three fairies are the whole phase (consolegameswiki; bases 10212-10214).
        new(DutyBattle.KeyOf(20062), 1, "Puck, Peaseblossom and Mustardseed", new(100f, 0f, 100f),
            [new(10214, 8355, "Puck", true), new(10213, 8356, "Peaseblossom", true), new(10212, 8357, "Mustardseed", true)],
            [], Leads: 3),
        // Containment Bay P1T6: the three Demiurges fight while Sophia is invulnerable (consolegameswiki; bases 6029-6031).
        new(DutyBattle.KeyOf(20041), 1, "the Demiurges", new(0.2f, 0f, 0.1f),
            [new(6031, 5204, "the First Demiurge", true), new(6029, 5202, "the Second Demiurge", true), new(6030, 5203, "the Third Demiurge", true)],
            [], Leads: 3),
        // the Final Day: the Endsinger's necklace, kakodaimon, is the add phase (consolegameswiki; base 13559, four after the Endsinger).
        new(DutyBattle.KeyOf(20079), 1, "Kakodaimon", new(100f, 0f, 100f),
            [new(13559, 10447, "kakodaimon", true)],
            [], Leads: 1),
        // the Limitless Blue (Hard): Bismarck cannot be hit in phases 1 and 2: the Vundu harpooners, then ul'sanuwa and so'sanuwa (consolegameswiki; bases 3826-3829).
        new(DutyBattle.KeyOf(20033), 1, "Vundu harpooners", new(-15.8f, -0.1f, 0.2f),
            [new(3827, 3653, "vuk'maii Vundu", true), new(3826, 3652, "lan'maii Vundu", true)],
            [], Leads: 2),
        new(DutyBattle.KeyOf(20033), 2, "Ul'sanuwa and So'sanuwa", new(-15.8f, -0.1f, 0.2f),
            [new(3829, 3655, "ul'sanuwa", true), new(3828, 3654, "so'sanuwa", true)],
            [], Leads: 2),
        // the Unmaking: Enuo is untargetable in the shadow phase (consolegameswiki; bases 19900 and 19901). The count of uncast shadows is a guess.
        new(DutyBattle.KeyOf(20108), 1, "Looming Shadow", new(100f, 0f, 100f),
            [new(19900, 14752, "looming shadow", true), new(19901, 14753, "uncast shadow"), new(19901, 14753, "uncast shadow"),
             new(19901, 14753, "uncast shadow")],
            [], Leads: 1),
        // Thordan's Reign: Ser Adelphel and Ser Janlenoux are one wave of the knights while Thordan is away (consolegameswiki; bases 5205 and 5206).
        new(DutyBattle.KeyOf(20036), 1, "Ser Adelphel and Ser Janlenoux", new(0.1f, 0f, -0.1f),
            [new(5205, 3634, "Ser Adelphel", true), new(5206, 3635, "Ser Janlenoux", true)],
            [], Leads: 2),
        // Hades's Elegy: the shades come before Hades: Nabriales, Lahabrea and Igeyorhm, Ascian prime (bases 11300-11303 sit next to Hades 11292, name links 9180-9183; 11351, the pair's combined name, has no model). Same arena.
        new(DutyBattle.KeyOf(20067), 1, "Nabriales's shade", new(100f, 0f, 115f),
            [new(11300, 9180, "Nabriales's shade", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(20067), 2, "Lahabrea's and Igeyorhm's shades", new(100f, 0f, 115f),
            [new(11301, 9181, "Lahabrea's shade", true), new(11302, 9182, "Igeyorhm's shade", true)],
            [], Leads: 2),
        new(DutyBattle.KeyOf(20067), 3, "Ascian prime's shade", new(100f, 0f, 115f),
            [new(11303, 9183, "Ascian prime's shade", true)],
            [], Leads: 1),
        // Kugane Ohashi: Yojimbo turns into Gilgamesh at 80% (consolegameswiki; bases 9725 and 9728). The main entry is Gilgamesh, the final form.
        new(DutyBattle.KeyOf(20059), 1, "Yojimbo", new(100.5f, 0f, 100.2f),
            [new(9725, 7570, "Yojimbo", true)],
            [], Leads: 1),
        // Binding Coil of Bahamut, Turn 5: three scourges of Meracydia stand before Twintania (consolegameswiki; base 2023, block 2021-2026). Same arena.
        new(DutyBattle.KeyOf(30006), 1, "scourges of Meracydia", new(-3f, 50.01f, -7f),
            [new(2023, 2176, "the scourge of Meracydia", true), new(2023, 2176, "the scourge of Meracydia", true), new(2023, 2176, "the scourge of Meracydia", true)],
            [], Leads: 1),
        // Second Coil of Bahamut, Turn 4: Nael is invulnerable at 65%: three Dalamud spawn fight (consolegameswiki; base 2748). Same arena.
        new(DutyBattle.KeyOf(30010), 1, "Dalamud spawn", new(0f, -0.05f, 0f),
            [new(2748, 2634, "Dalamud spawn", true), new(2748, 2634, "Dalamud spawn", true), new(2748, 2634, "Dalamud spawn", true)],
            [], Leads: 1),
        // Final Coil of Bahamut, Turn 4: at 52% Bahamut Prime is away and the dragons of Meracydia fight (consolegameswiki; bases 3307-3312). Same arena.
        new(DutyBattle.KeyOf(30019), 1, "dragons of Meracydia", new(450f, 0f, -2f),
            [new(3307, 3213, "the storm of Meracydia", true), new(3310, 3215, "the blood of Meracydia", true), new(3309, 3214, "the pain of Meracydia", true),
             new(3312, 3217, "the gust of Meracydia", true), new(3311, 3216, "the sin of Meracydia", true)],
            [], Leads: 2),
        // Alexander, the Fist of the Father: Faust is the first boss, the Oppressor the second (consolegameswiki; bases 3774-3778). Same arena.
        new(DutyBattle.KeyOf(30021), 1, "Faust", new(-0.04f, -24f, -146.51f),
            [new(3774, 3745, "Faust", true)],
            [], Leads: 1),
        // Alexander, the Cuff of the Son: Blaster, Brawler and Swindler come before Vortexer, each on its own tier of the corridor: the planmap's boss start markers at y -26, -20 and -14 (LVD_gimmick_03h); place names 1719-1721.
        new(DutyBattle.KeyOf(30031), 1, "Blaster", new(0f, -25.9f, -121.3f),
            [new(5393, 4699, "Blaster", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(30031), 2, "Brawler", new(0f, -19.9f, -184.2f),
            [new(5398, 4703, "Brawler", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(30031), 3, "Swindler", new(0f, -14f, -248.1f),
            [new(5403, 4705, "Swindler", true)],
            [], Leads: 1),
        // Alexander, the Burden of the Son: Onslaughter, Brawler and Vortexer, Swindler and Blaster come before Brute Justice, who is the main entry (consolegameswiki; bases 5413-5425). Same arena.
        new(DutyBattle.KeyOf(30033), 1, "Onslaughter", new(0f, 10.5f, 0.2f),
            [new(5413, 4707, "Onslaughter", true)],
            [], Leads: 1),
        new(DutyBattle.KeyOf(30033), 2, "Brawler and Vortexer", new(0f, 10.5f, 0.2f),
            [new(5421, 4703, "Brawler", true), new(5419, 4706, "Vortexer", true)],
            [], Leads: 2),
        new(DutyBattle.KeyOf(30033), 3, "Swindler and Blaster", new(0f, 10.5f, 0.2f),
            [new(5420, 4705, "Swindler", true), new(5417, 4699, "Blaster", true)],
            [], Leads: 2),
        // Alphascape V2.0: Midgardsormr leaves and the ancient dragon fights (consolegameswiki; base 9292). Same arena.
        new(DutyBattle.KeyOf(30070), 1, "ancient dragon", new(100.8f, 0f, 98.4f),
            [new(9292, 7645, "ancient dragon", true)],
            [], Leads: 1),
        // the Orbonne Monastery: Ultima summons three demi-Lucavi first (consolegameswiki; bases 9780-9783). Same platform as the main entry (planmap LVD_BOSS_04).
        new(DutyBattle.KeyOf(30077), 1, "Demi-Lucavi", new(600.9f, -600f, -601.1f),
            [new(9780, 7912, "Demi-Famfrit", true), new(9782, 7914, "Demi-Belias", true), new(9783, 7911, "Demi-Hashmal", true)],
            [], Leads: 3),
        // Dun Scaith: Diabolos fights before Diabolos Hollow (consolegameswiki; bases 6407 and 6408). Same arena.
        new(DutyBattle.KeyOf(30047), 1, "Diabolos", new(350f, -300f, -445f),
            [new(6407, 2564, "Diabolos", true)],
            [], Leads: 1),
        // the Tower at Paradigm's Breach: False Idol leads into Her Inflorescence (consolegameswiki; bases 12685 and 12688). Same arena (planmap LVD_Boss_04).
        new(DutyBattle.KeyOf(30105), 1, "False Idol", new(-700.1f, 600f, -702.3f),
            [new(12685, 9948, "False Idol", true)],
            [], Leads: 1),
        // Windurst: the Third Walk: Shinryu Paradox fights before the Hollow King (consolegameswiki; base 19858). Same arena (planmap Boss4_base).
        new(DutyBattle.KeyOf(30163), 1, "Shinryu Paradox", new(819.9f, -879f, -820.2f),
            [new(19858, 14729, "Shinryu Paradox", true)],
            [], Leads: 1),
    ];

    // Places: the duty's own trigger and start markers, moved onto open floor where a marker has none.
    internal static readonly PreBattle[] All =
    [
        new(155, 1, "12th Legion", new(-34.37f, 18.53f, 134.46f),
            [new(7326, 5948, "12th Legion secutor"), new(7327, 5949, "12th Legion signifer"), new(7327, 5949, "12th Legion signifer"),
             new(7325, 5947, "12th Legion laquearius"), new(7325, 5947, "12th Legion laquearius")],
            RhalgrAllies),
        // The trigger centre (-18.51, 6.17, 71.31) hangs above a narrow passage; the floor opens 7 m west.
        new(155, 2, "Reapers", new(-25.51f, 2.82f, 70.81f),
            [new(7336, 5958, "12th Legion reaper"), new(7336, 5958, "12th Legion reaper"), new(7325, 5947, "12th Legion laquearius"),
             new(7326, 5948, "12th Legion secutor"), new(7327, 5949, "12th Legion signifer"), new(7327, 5949, "12th Legion signifer")],
            RhalgrAllies),
        new(155, 3, "Ferae Domitae", new(49.34f, 0f, 5.47f),
            [new(7333, 5955, "Ferae Domitae blade-wolf"), new(7334, 5956, "Ferae Domitae spear-wolf"),
             new(7335, 5957, "Ferae Domitae bow-wolf"), new(7335, 5957, "Ferae Domitae bow-wolf"),
             new(7325, 5947, "12th Legion laquearius"), new(7326, 5948, "12th Legion secutor")],
            RhalgrAllies),
        new(155, 4, "Fordola", new(85.27f, .48f, -66.32f),
            [new(7331, 5953, "Fordola rem Lupis", true), new(7330, 5952, "Skulls mage"), new(7330, 5952, "Skulls mage"),
             new(7328, 5950, "Skulls blade"), new(7329, 5951, "Skulls spear")],
            RhalgrAllies),
        new(191, 1, "Eulmoran soldiers", new(-.41f, -5.09f, -101.8f),
            [new(10582, 8645, "Eulmoran soldier"), new(10598, 8645, "Eulmoran soldier"), new(10599, 8645, "Eulmoran soldier"),
             new(10582, 8645, "Eulmoran soldier"), new(10598, 8645, "Eulmoran soldier")],
            [new(10597, 5239, "Alisaie"), new(10592, 729, "Y'shtola"), new(10595, 1492, "Urianger")]),
        new(191, 2, "red and blue jongleurs", new(-1.07f, 6f, -35.3f),
            [new(10585, 8648, "red jongleur", true), new(10584, 8649, "blue jongleur", true)],
            [new(10596, 4130, "Alphinaud")], Leads: 2, Music: "BGM_CALCO_BRINA_BATTLE"),
        // Faded Memories: the shades Elidibus raises, in the duty's order. Places: the duty's own markers.
        new(0x80000000u | 5041, 1, "Scions", new(-124.22f, -281.11f, 172.55f),
            [new(12046, 9348, "Thancred"), new(12047, 8378, "Y'shtola"), new(12048, 5573, "Yda"), new(12049, 9666, "Papalymo")],
            []),
        new(0x80000000u | 5041, 2, "Gaius and tribunes", new(-187.07f, -281.11f, 200.78f),
            [new(12053, 2136, "Gaius van Baelsar", true), new(12050, 2118, "Livia sas Junius"),
             new(12051, 2160, "Rhitahtyn sas Arvina"), new(12052, 2135, "Nero tol Scaeva")],
            []),
        new(0x80000000u | 5041, 3, "Crystal Braves", new(-186.09f, -281.11f, 253.65f),
            [new(12057, 9674, "Ilberd", true), new(12056, 9672, "Laurentius"), new(12055, 9671, "Yuyuhase")],
            []),
        new(0x80000000u | 5041, 4, "Heavens' Ward", new(-252.1f, -266f, 302.95f),
            [new(12061, 3632, "King Thordan", true), new(12060, 3633, "Ser Zephirin"),
             new(12058, 3639, "Ser Grinnaux"), new(12059, 3642, "Ser Charibert")],
            []),
        new(0x80000000u | 5041, 5, "Aymeric, Raubahn and Lucia", new(-158.1f, -266f, 350.3f),
            [new(12063, 7869, "Aymeric", true), new(12062, 4739, "Flame General Aldynn"), new(12064, 9675, "Lucia")],
            []),
        new(0x80000000u | 5041, 6, "Nidhogg", new(-224.13f, -266f, 441.53f),
            [new(12065, 3458, "Nidhogg", true)],
            []),
        new(0x80000000u | 5041, 7, "Magnai, Sadu and Grynewaht", new(-279.34f, -244.74f, 525.78f),
            [new(12068, 9676, "Magnai", true), new(12069, 9677, "Sadu", true), new(12067, 5576, "Grynewaht", true)],
            [], Leads: 3),
        new(0x80000000u | 5041, 8, "Hien and Yugiri", new(-324.34f, -229.19f, 596.56f),
            [new(12071, 6148, "Hien", true), new(12070, 9678, "Yugiri", true)],
            [], Leads: 2),
        new(0x80000000u | 5041, 9, "Zenos", new(-300.89f, -229.19f, 651.44f),
            [new(12072, 6039, "Zenos yae Galvus", true)],
            []),
        // The Will of the Moon: the same spot as the duty's own entry, which stands at Nhaama's Retreat.
        new(0x80000000u | 5026, 1, "Sadu", new(-210.3f, 2.7f, 519.3f),
            [new(9376, 6152, "Sadu Heavensflame", true)],
            []),
        // Death Unto Dawn: the stages before Ifrit, each with the Scions who hold it.
        new(0x80000000u | 5044, 1, "Lunar Odin", new(146.5f, -16.01f, 69.5f),
            [new(12800, 10034, "Lunar Odin", true)],
            [new(12779, 9348, "Thancred"), new(12780, 8378, "Y'shtola"), new(12778, 9349, "Urianger")]),
        new(0x80000000u | 5044, 2, "Lunar Ravana", new(-142f, -16f, 68f),
            [new(12801, 10037, "Lunar Ravana", true)],
            [new(12775, 10011, "G'raha Tia"), new(12773, 9869, "Alisaie")]),
        // As Goes Light, So Goes Darkness: the Vault's guards (the entry's old content), then the two knights.
        new(150, 1, "Vault guards", new(-9f, -300f, 86.8f),
            [new(5258, 3841, "Vault ostiary", true), new(5262, 3842, "Vault friar"), new(5263, 3842, "Vault friar"),
             new(5261, 4401, "Vault auditor"), new(5261, 4401, "Vault auditor")],
            [new(5271, 4595, "Aymeric the Blue"), new(5272, 4596, "Artoirel Ironbone"), new(5270, 713, "Thancred")]),
        new(150, 2, "knights of day and night", new(1f, -300f, -30f),
            [new(5266, 4598, "diurnal knight", true), new(5267, 4599, "nocturnal knight", true), new(5264, 3843, "Vault deacon")],
            [new(5271, 4595, "Aymeric the Blue"), new(5272, 4596, "Artoirel Ironbone")], Leads: 2),
        new(160, 1, "bridge guard", new(-142.16f, 40.2f, -59.75f),
            [new(6902, 5972, "12th Legion predator", true), new(6902, 5972, "12th Legion predator", true),
             new(6793, 5968, "12th Legion hoplomachus"), new(6793, 5968, "12th Legion hoplomachus"),
             new(6794, 5969, "12th Legion signifer"), new(6794, 5969, "12th Legion signifer")],
            [new(6787, 5659, "Conrad Farsight"), new(6786, 5970, "Lyse"), new(6788, 5964, "Arenvald")]),
        new(61, 1, "false inquisitor", new(-891f, 228f, -1f),
            [new(1746, 2083, "Inquisitor Guillaime", true), new(1748, 1293, "wyrmhound"),
             new(1748, 1293, "wyrmhound"), new(1748, 1293, "wyrmhound")],
            [new(1750, 2085, "Drillemont the Honest"), new(1751, 2086, "House Durendaire knight"), new(1752, 2086, "House Durendaire knight")]),
        // Feint and Strike: the raid on Swiftperch (scene 208 leads in), then the masked mage. The Ascian's
        // track belongs to him alone.
        new(36, 1, "Baenryss", new(658.8f, 9.5f, 489.6f),
            [new(906, 1373, "Baenryss of the Deep", true), new(907, 978, "drowned outranger"), new(908, 977, "drowned brawler"),
             new(914, 975, "drowned diviner"), new(915, 976, "drowned saltmage")],
            [new(910, 982, "Ryssfloh"), new(909, 836, "Glazrael Saltwind"), new(911, 981, "Yellowjacket"), new(912, 981, "Yellowjacket")],
            Music: NormalTrack, Cut: 208),
        new(181, 1, "imperial raiders", new(558.23f, .23f, 788.95f),
            [new(8626, 5579, "imperial eques", true), new(8626, 5579, "imperial eques", true),
             new(8627, 5577, "imperial hoplomachus"), new(8627, 5577, "imperial hoplomachus"), new(8628, 5581, "imperial signifer")],
            [new(8624, 7054, "Tansui the Foxed"), new(8622, 6381, "Yugiri Mistwalker"), new(8620, 4130, "Alphinaud"),
             new(8633, 7136, "Confederate lancer")], Cut: 1676),
        // The next batch: the fights that came before each main entry's final one. Cut is the journal scene that
        // starts the fight; 12 and 38 end in the masked mage, whose track belongs to him alone.
        new(12, 1, "Quzal Huatotl", new(-299.6f, 21.2f, 161.2f),
            [new(924, 946, "Quzal Huatotl the Shrieker", true), new(925, 193, "Ixali lostwing"),
             new(926, 194, "Ixali slowbeak"), new(927, 947, "Ixali sincaller")],
            [new(922, 948, "Galfrid the Gallant"), new(923, 517, "Miraudont the Madder"),
             new(550, 621, "Gods' Quiver bow"), new(551, 622, "Wood Wailer lance")],
            Music: NormalTrack, Cut: 58),
        new(38, 1, "Garibald", new(258.2f, -19.4f, -129.7f),
            [new(891, 949, "Garibald the Fargone", true), new(892, 974, "lawless bowman"), new(893, 973, "lawless fistfighter"),
             new(896, 972, "lawless spellweaver"), new(897, 971, "lawless cursedealer")],
            [new(887, 936, "Owyne"), new(888, 935, "Papashan"), new(894, 970, "Sultansworn elite"), new(895, 970, "Sultansworn elite")],
            Music: NormalTrack, Cut: 194),
        new(65, 1, "prison guard", new(-402f, -2f, -272f),
            [new(2169, 2093, "5th Cohort optio", true), new(2170, 1811, "5th Cohort eques"), new(2171, 1813, "5th Cohort signifer"),
             new(2176, 1809, "5th Cohort hoplomachus"), new(2175, 2090, "5th Cohort medicus")],
            [new(2172, 1418, "Biggs"), new(2173, 1502, "Wedge")], Cut: 258),
        new(107, 1, "VIth Legion patrol", new(-750f, -36f, 10f),
            [new(4203, 4148, "imperial centurion", true), new(4202, 2234, "imperial hoplomachus"), new(4202, 2234, "imperial hoplomachus"),
             new(4202, 2234, "imperial hoplomachus"), new(4204, 4147, "imperial medicus")],
            [new(4164, 4130, "Alphinaud")]),
        new(167, 1, "Ferae Domitae", new(503.44f, 111.28f, -122.2f),
            [new(7241, 5976, "Ferae Domitae spear-wolf"), new(7241, 5976, "Ferae Domitae spear-wolf"), new(7241, 5976, "Ferae Domitae spear-wolf"),
             new(7242, 5977, "Ferae Domitae bow-wolf"), new(7242, 5977, "Ferae Domitae bow-wolf")],
            [new(7243, 4130, "Alphinaud")]),
        // Naadam: the two khagans' fights at the ovoo, then the imperials (the main entry). One point for all three.
        new(0x80000000u | 5008, 1, "Magnai", new(491f, 39f, -453.1f),
            [new(6968, 6153, "Magnai the Older", true), new(6960, 6156, "Oroniri warrior"), new(6960, 6156, "Oroniri warrior"),
             new(6961, 6157, "Oroniri hunter")],
            [new(6957, 6148, "Hien"), new(6955, 6146, "Lyse"), new(6956, 5575, "Gosetsu Everfall"), new(6958, 6149, "Cirina of the Laughing Reeds")]),
        new(0x80000000u | 5008, 2, "Sadu", new(491f, 39f, -453.1f),
            [new(6969, 6152, "Sadu Heavensflame", true), new(6964, 6162, "Dotharli warrior"), new(6965, 6163, "Dotharli hunter"),
             new(6975, 6336, "stellar chuluu")],
            [new(6957, 6148, "Hien"), new(6955, 6146, "Lyse"), new(6956, 5575, "Gosetsu Everfall"), new(6958, 6149, "Cirina of the Laughing Reeds")]),
        new(0x80000000u | 5065, 1, "Furcas", new(488.1f, 10.8f, -426.6f),
            [new(15729, 12066, "Furcas", true), new(15730, 12067, "visitant voidskipper"), new(15730, 12067, "visitant voidskipper"),
             new(15732, 12069, "visitant persona")],
            []),
        // The Key to Victory: the ambush at the Saltery before the Avenger. A Spectacle for the Ages: the grand melee
        // before the duel. The Protector and the Destroyer: Otis Oathbroken's platform before Gwyddrud.
        new(158, 1, "Saltery ambush", new(-288.06f, 11.3f, 202.39f),
            [new(7807, 6357, "12th Legion colossus", true), new(7808, 6358, "12th Legion vanguard"), new(7808, 6358, "12th Legion vanguard"),
             new(7812, 6359, "12th Legion slasher"), new(7812, 6359, "12th Legion slasher")],
            [new(7804, 5970, "Lyse"), new(7805, 4130, "Alphinaud"), new(7806, 713, "Thancred"), new(7810, 6356, "Wiscar")]),
        new(0x80000000u | 5001, 1, "Grand melee", new(-62.58f, 298.9f, -205.33f),
            [new(5456, 4741, "Storm Commander Rhiki", true), new(5457, 4742, "Serpent Commander Heuloix", true),
             new(5455, 4740, "Pipin of the Steel Heart"), new(5439, 4733, "flame veteran"), new(5438, 4729, "storm veteran")],
            [new(5452, 4738, "Emmanellain the Lofty"), new(5451, 4737, "the Mongrel"), new(5449, 4735, "Aymeric the Blue"),
             new(5450, 4736, "Lucia the Radiant")], Leads: 2),
        new(0x80000000u | 5075, 1, "Otis Oathbroken", new(350f, 70f, -14f),
            [new(17218, 13168, "Otis Oathbroken", true), new(17213, 13162, "Everkeep aerostat"), new(17213, 13162, "Everkeep aerostat"),
             new(17222, 13163, "Everkeep turret"), new(17217, 13164, "Everkeep sentry R10")],
            [new(17208, 12487, "Wuk Lamat"), new(17209, 9869, "Alisaie")]),
        .. Duties,
    ];

    internal static PreBattle? Find(uint key) => Array.Find(All, p => p.Key == key);
    // The QuestBattle row behind a battle: a pre entry's own quest battle, anything else unchanged.
    internal static uint QuestBattleOf(uint battle) => Find(battle)?.Battle ?? battle;
}

internal static class QuestRosterMap
{
    // Compact encounters drawn from one phase of each duty. NameId 0 denotes an ENpc resident.
    private static readonly QuestActor Golem = new(549, 30, "Clay golem", true);
    internal static readonly QuestRoster[] All =
    [
        new(11, 54, "Chasing Shadows",
            [new(548, 939, "Frenzied elm", true)],
            [new(1002275, 0, "Yda"), new(1002276, 0, "Papalymo")]),
        new(35, 133, "Lurkers in the Grotto",
            [new(903, 940, "Frenzied goobbue", true), new(902, 941, "Frenzied mossback")],
            [new(904, 1374, "Cultured conjurer")]),
        new(37, 140, "Underneath the Sultantree",
            [new(898, 945, "Blanga", true), new(885, 942, "Lesser blanga")],
            [new(889, 713, "Thancred")]),
        new(15, 69, "Spirithold Broken", [Golem], []),
        new(29, 203, "Just Deserts", [Golem], []),
        new(18, 189, "Way Down in the Hole", [Golem], []),
        new(12, 59, "To Guard a Guardian",
            [new(930, 617, "masked mage", true), new(929, 980, "lesser gargoyle")],
            [new(920, 619, "Yda"), new(921, 620, "Papalymo")]),
        new(36, 209, "Feint and Strike",
            [new(918, 617, "masked mage", true), new(917, 980, "lesser gargoyle")],
            [new(913, 729, "Y'shtola")]),
        new(38, 195, "Duty, Honor, Country",
            [new(900, 617, "masked mage", true), new(899, 980, "lesser gargoyle")],
            [new(889, 713, "Thancred")]),
        new(44, 76, "Into a Copper Hell",
            [new(960, 991, "Filthy bodyguard"), new(961, 989, "Boastful bodyguard"),
             new(962, 990, "Raucous bodyguard")], []),
        new(45, 84, "Lord of the Inferno",
            [new(967, 992, "Highcant Hatsugg Chah", true), new(968, 256, "Amalj'aa bruiser"),
             new(969, 251, "Amalj'aa ranger"), new(970, 248, "Amalj'aa halberdier")],
            [new(963, 993, "Flame sergeant"), new(964, 994, "Flame gladiator"), new(966, 1005, "Flame thaumaturge")]),
        new(46, 217, "The Company You Keep (Twin Adder)",
            [new(1020, 996, "imperial decurion", true), new(1023, 995, "imperial funditor"), new(1022, 997, "imperial imaginifer"), new(1021, 998, "imperial bestiarius")],
            [new(1017, 1001, "serpent gladiator"), new(1018, 1176, "serpent conjurer"), new(1019, 999, "serpent archer")]),
        new(48, 218, "The Company You Keep (Maelstrom)",
            [new(1020, 996, "imperial decurion", true), new(1023, 995, "imperial funditor"), new(1022, 997, "imperial imaginifer"), new(1021, 998, "imperial bestiarius")],
            [new(1030, 1003, "storm marauder"), new(1031, 1002, "storm conjurer"), new(1032, 1004, "storm archer")]),
        new(47, 219, "The Company You Keep (Immortal Flames)",
            [new(1020, 996, "imperial decurion", true), new(1023, 995, "imperial funditor"), new(1022, 997, "imperial imaginifer"), new(1021, 998, "imperial bestiarius")],
            [new(966, 1005, "flame thaumaturge"), new(1025, 1006, "flame conjurer"), new(965, 1007, "flame pugilist")]),
        new(64, 256, "Every Little Thing She Does Is Magitek",
            [new(1958, 2089, "magitek vanguard H-1"), new(1873, 1810, "5th Cohort laquearius"), new(1874, 1811, "5th Cohort eques"), new(1875, 1812, "5th Cohort secutor")],
            [new(1876, 1486, "Cid"), new(2173, 1502, "Wedge")]),
        new(65, 259, "Escape from Castrum Centri",
            [new(2178, 297, "magitek colossus", true), new(2180, 2093, "5th Cohort optio"), new(2177, 2089, "magitek vanguard H-1"),
             new(2170, 1811, "5th Cohort eques"), new(2171, 1813, "5th Cohort signifer")],
            [new(2044, 620, "Papalymo"), new(2045, 1492, "Urianger"), new(2172, 1418, "Biggs")]),
        new(89, 580, "Guardian of Eorzea",
            [new(3101, 2872, "Hoary Boulder", true), new(3102, 2873, "Coultenet the Cultured")],
            []),
        new(111, 792, "At the End of Our Hope",
            [new(4316, 4116, "wild-eyed swordsman"), new(4318, 4126, "cane-waving heretic"), new(4319, 4127, "spell-weaving heretic")],
            []),
        new(104, 0, "A Series of Unfortunate Events",
            [new(4096, 4128, "lan'laii Gundu"), new(4097, 3502, "nat'laii Gundu"), new(4098, 3503, "vuk'laii Gundu")],
            [new(4099, 4129, "Emmanellain the Lofty"), new(1738, 2082, "Haurchefant of the Silver Fuller")]),
        new(105, 796, "Divine Intervention",
            [new(4112, 3850, "Ser Grinnaux the Bull", true), new(4113, 4131, "Ser Paulecrain Coldfire")],
            [new(4111, 4130, "Alphinaud")]),
        new(106, 0, "Keeping the Flame Alive",
            [new(3494, 3119, "Ilberd of the Dull Blade", true), new(3951, 3120, "Golden Eye Yuyuhase"), new(3978, 2064, "Legless Laurentius"), new(3954, 4137, "Crystal Brave conjurer")],
            [new(3974, 4130, "Alphinaud"), new(3512, 3127, "Yugiri Mistwalker"), new(3783, 4133, "Raubahn")]),
        new(109, 854, "Fire and Blood",
            [new(3843, 4142, "Ser Charibert the Stern", true), new(4171, 4143, "Temple Knight magicker")],
            [new(4162, 4130, "Alphinaud"), new(4169, 4144, "the Mongrel")]),
        new(110, 895, "Close Encounters of the VIth Kind",
            [new(3868, 3818, "Regula van Hydrus", true), new(4158, 4150, "1st Maniple centurion"), new(4160, 4152, "1st Maniple signifer"), new(4161, 4153, "1st Maniple sagittarius")],
            [new(3974, 4130, "Alphinaud"), new(3984, 1394, "Estinien Wyrmblood"), new(913, 729, "Y'shtola")]),
        new(155, 1394, "In Crimson It Began",
            [new(7332, 5954, "Zenos yae Galvus", true)],
            []),
        new(163, 0, "The Time between the Seconds",
            [new(7082, 6039, "Zenos yae Galvus", true)],
            [new(6492, 5574, "Yugiri Mistwalker")]),
        new(181, 1677, "Hope on the Waves",
            [new(6633, 6141, "imperial centurion", true), new(6757, 6143, "imperial hastatus"), new(6496, 5577, "imperial hoplomachus"), new(4204, 4147, "imperial medicus")],
            [new(8624, 7054, "Tansui the Foxed"), new(8620, 4130, "Alphinaud"), new(6492, 5574, "Yugiri Mistwalker")]),
        new(191, 2041, "A Feast of Lies",
            [new(10586, 8374, "Ran'jit", true)],
            [new(10071, 8378, "Y'shtola"), new(6090, 5239, "Alisaie"), new(10596, 4130, "Alphinaud")]),
        new(180, 1741, "Return to the Rift",
            [new(7741, 5625, "level checker"), new(6825, 6263, "magna roader"), new(6825, 6263, "magna roader")],
            [new(8606, 7142, "Alpha"), new(8609, 1486, "Cid")]),
        new(20, 35, "That Old Familiar Feeling",
            [new(630, 925, "nameless attacker"), new(630, 925, "nameless attacker"), new(630, 925, "nameless attacker")],
            [new(629, 690, "Aldis, Sword of Nald")]),
        new(21, 36, "The Face of Thal",
            [new(636, 928, "Kindness of the Alacran"), new(633, 929, "Temperance of the Alacran"), new(634, 1306, "Diligence of the Alacran")],
            [new(638, 689, "Mylla Swordsong")]),
        new(23, 43, "The Rematch",
            [new(1324, 969, "Leavold, Sword of Thal", true), new(635, 1304, "Charity of the Alacran"), new(637, 1307, "Humility of the Alacran")],
            [new(629, 690, "Aldis, Sword of Nald"), new(638, 689, "Mylla Swordsong")]),
        new(30, 164, "The Spirit Is Willing",
            [new(674, 756, "Temperance of the Alacran"), new(675, 757, "Kindness of the Alacran"), new(700, 829, "Alacran bloodhound")],
            [new(694, 823, "Chuchuto Brightstar")]),
        new(31, 165, "Keeping the Spirit Alive",
            [new(696, 751, "Hamon Holyfist", true)],
            []),
        new(34, 166, "Return of the Holyfist",
            [new(706, 907, "Weggfarr Wideaxe", true), new(700, 829, "Alacran bloodhound"), new(701, 830, "Alacran war hound")],
            [new(705, 751, "Hamon Holyfist"), new(694, 823, "Chuchuto Brightstar")]),
        new(25, 37, "Axe in the Stone",
            [new(326, 561, "megalocrab"), new(326, 825, "molting megalocrab"), new(957, 827, "island megalocrab")],
            [new(713, 824, "Solkwyb the Enlightened")]),
        new(26, 38, "The Mountain That Strides",
            [new(996, 834, "scarred jackal", true), new(995, 833, "pack jackal"), new(998, 835, "pack jackal")],
            [new(713, 824, "Solkwyb the Enlightened")]),
        new(28, 41, "Bringing Down the Mountain",
            [new(994, 906, "Kujata", true), new(995, 833, "pack jackal")],
            [new(713, 824, "Solkwyb the Enlightened"), new(715, 826, "Broenbhar Rocksplitter")]),
        new(55, 21, "Lance of Destiny",
            [new(1741, 1942, "Kamapuaa", true)],
            []),
        new(10, 28, "Proof of Might",
            [new(547, 614, "Foulques of the Mist", true)],
            []),
        new(5, 11, "To Catch a Poacher",
            [new(79, 140, "Coeurlclaw poacher"), new(81, 240, "boar poacher"), new(311, 241, "wolf poacher")],
            [new(539, 598, "Leih Aliapoh")]),
        new(3, 14, "The One That Got Away",
            [new(540, 600, "Pawah Mujuuk the Ghost", true), new(1430, 601, "Coeurlclaw falconer"), new(1428, 602, "hunting falcon")],
            [new(539, 598, "Leih Aliapoh"), new(542, 599, "Silvairre the Virtuous")]),
        new(95, 688, "Cloying Victory",
            [new(3466, 3159, "Aisibhir Badwind", true), new(3462, 3153, "Bloody Executioner deckhand"), new(3465, 3156, "Bloody Executioner gunner")],
            [new(3398, 3133, "Captain Jacke"), new(3394, 3129, "V'kebbe the Stray")]),
        new(16, 8, "Trial by Water",
            [new(298, 142, "young antelope stag"), new(298, 142, "young antelope stag"), new(59, 56, "water sprite")],
            [new(551, 622, "Wood Wailer lance")]),
        new(17, 19, "In Nature's Embrace",
            [new(301, 596, "Akoman", true)],
            [new(558, 628, "Sylphie Sweetwind")]),
        new(40, 51, "The Threat of Superiority",
            [new(674, 756, "Temperance of the Alacran"), new(675, 757, "Kindness of the Alacran"), new(701, 830, "Alacran war hound")],
            []),
        new(43, 168, "Facing Your Demons",
            [new(682, 841, "Mormo", true), new(1239, 1213, "Mormo's missionary")],
            [new(683, 842, "Cocobygo the Craven"), new(684, 843, "Cocobani the Cold"), new(685, 844, "Cocobezi the Contemplative")]),
        new(51, 45, "Over the Rails",
            [new(2050, 1951, "Morningstar boatswain"), new(2051, 1952, "Morningstar falmadair"), new(2052, 1953, "Morningstar navigator"), new(2057, 1954, "Morningstar gunner")],
            [new(2048, 1493, "Foreseer K'lyhia")]),
        new(53, 48, "Sinking Doesmaga",
            [new(2080, 1500, "Doesmaga Poisonheart", true), new(2078, 1968, "Morningstar topman"), new(2079, 1969, "Morningstar cosier")],
            [new(2048, 1493, "Foreseer K'lyhia")]),
        new(68, 330, "Parley in the Sagolii",
            [new(1558, 1421, "Jenlyns Straightblade", true), new(1664, 1911, "Sultansworn elite"), new(1665, 1912, "Sultansworn squire")],
            []),
        new(69, 332, "Keeping the Oath",
            [new(1561, 1894, "Death's Embrace master", true), new(1560, 1893, "Death's Embrace executioner"), new(1562, 1895, "Death's Embrace assassin")],
            [new(1557, 1808, "Solkzagyl the Loyal"), new(1663, 1421, "Jenlyns Straightblade")]),
        new(125, 976, "This Little Sword of Mine",
            [new(1557, 1808, "Solkzagyl the Loyal", true)],
            []),
        new(71, 340, "Five Easy Pieces",
            [new(1600, 1416, "Widargelt the Watcher", true)],
            []),
        new(132, 960, "Appetite for Destruction",
            [new(4650, 4228, "H'raha Tia Fistborn", true)],
            [new(1600, 1416, "Widargelt the Watcher"), new(4565, 4226, "O'tchakha of the Endless Day")]),
        new(66, 320, "Pride and Duty (Will Take You from the Mountain)",
            [new(1719, 1936, "crazed archelon"), new(1720, 1937, "crazed notochelone"), new(1722, 1939, "crazed sprite")],
            [new(1588, 1391, "Curious Gorge")]),
        new(72, 336, "Into the Dragon's Maw",
            [new(1591, 1394, "Estinien Wyrmblood", true)],
            []),
        new(116, 936, "Sworn Upon a Lance",
            [new(4281, 4190, "Graoully", true), new(4236, 4185, "zombie dragon")],
            [new(4283, 4191, "Heustienne Truethrust")]),
        new(77, 325, "Doing It the Bard Way",
            [new(1963, 2149, "Ixali sabreur", true), new(1841, 1778, "Ixali watchwolf"), new(1841, 1778, "Ixali watchwolf")],
            []),
        new(78, 327, "Requiem for the Fallen",
            [new(1963, 2149, "Ixali sabreur", true), new(1841, 1778, "Ixali watchwolf"), new(1841, 1778, "Ixali watchwolf"), new(554, 193, "Ixali lostwing")],
            [new(1594, 1395, "Jehantel the Godsbow")]),
        new(133, 964, "The Ballad of Oblivion",
            [new(4511, 4239, "Ligeia", true)],
            [new(4508, 4236, "Serpent Captain Sanson Smyth"), new(4509, 4237, "Guydelot the Spent")]),
        new(99, 691, "The Crow Knows",
            [new(3474, 3165, "Karasu Redbeak", true), new(3476, 3166, "imperial shadow"), new(3477, 3167, "imperial nightshadow")],
            [new(3387, 3164, "Oboro Moonrise")]),
        new(100, 692, "Master and Student",
            [new(3389, 3172, "Gekkai the Blind", true), new(3390, 3168, "imperial darkshadow")],
            [new(3387, 3164, "Oboro Moonrise"), new(3388, 3169, "Tsubame Sunrise")]),
        new(131, 962, "In Her Defense",
            [new(4579, 4243, "Redway the Relinquished", true), new(4639, 4245, "Truehound gunner"), new(4640, 4246, "Truehound cutter")],
            [new(3387, 3164, "Oboro Moonrise")]),
        new(146, 992, "Our Answer",
            [new(4427, 4269, "Esteem", true), new(4429, 4271, "dark sprite"), new(4429, 4271, "dark sprite")],
            []),
        new(147, 994, "The Flame in the Abyss",
            [new(4512, 4324, "unmoving moogle"), new(4513, 4325, "malcontent moogle"), new(4514, 4326, "matted moogle"), new(4515, 4327, "mordacious moogle")],
            [new(4519, 4331, "Sidurgu of the Obsidian Heart")]),
        new(139, 995, "Absolution",
            [new(4746, 4332, "Ystride Godhand", true), new(4729, 4322, "Temple Knight heavy infantry"), new(4739, 4333, "Temple Knight light infantry")],
            [new(4519, 4331, "Sidurgu of the Obsidian Heart"), new(4733, 4321, "Rielle the Voiceless")]),
        new(118, 974, "A Joye-ful Reunion",
            [new(4322, 4201, "unstoppable aevis"), new(4322, 4201, "unstoppable aevis"), new(4323, 4202, "unstoppable dragonfly")],
            [new(4325, 4203, "House Haillenarte banneret"), new(4286, 4193, "Joye of Nine Faces")]),
        new(130, 975, "Rise of the Machinists",
            [new(4321, 4200, "unstoppable wyvern", true), new(4323, 4202, "unstoppable dragonfly"), new(4323, 4202, "unstoppable dragonfly")],
            [new(4285, 4192, "Rostnsthal the Reborn"), new(4286, 4193, "Joye of Nine Faces"), new(4328, 4204, "Stephanivien Brightsun")]),
        new(76, 348, "Heart of the Forest",
            [new(24, 24, "treant"), new(24, 24, "treant"), new(326, 561, "megalocrab")],
            [new(1675, 1422, "Raya-O-Senna"), new(1676, 1423, "A-Ruhn-Senna")]),
        new(74, 344, "Always Bet on Black",
            [new(1575, 2100, "Barbatos", true)],
            [new(1576, 2098, "Lostkin Kazagg Chah"), new(1577, 2099, "Dozol Meloc the Yea-sayer")]),
        new(126, 938, "The Defiant Ones",
            [new(4165, 4179, "barghest", true), new(4232, 4173, "Defiant burn mage"), new(4233, 4174, "Defiant strike mage")],
            [new(4210, 4178, "Lalai Darkeyes")]),
        new(162, 1526, "Shades of Shatotto",
            [new(6888, 5648, "Shatotto", true), new(7295, 5649, "gemstone golem")],
            []),
        new(79, 350, "Austerities of Flame",
            [new(1513, 1402, "Ifrit-Egi", true), new(134, 116, "fire sprite")],
            [new(1514, 1640, "Y'mhitra the Learned")]),
        new(80, 351, "Austerities of Earth",
            [new(2203, 1403, "Titan-Egi", true), new(131, 113, "earth sprite")],
            [new(1514, 1640, "Y'mhitra the Learned")]),
        new(81, 354, "Austerities of Wind",
            [new(2209, 1404, "Garuda-Egi", true), new(133, 115, "wind sprite")],
            [new(1514, 1640, "Y'mhitra the Learned")]),
        new(82, 355, "Primal Burdens",
            [new(2218, 1651, "Tristan Nightflicker", true), new(2219, 2148, "Belias-Egi")],
            [new(1514, 1640, "Y'mhitra the Learned")]),
        new(149, 967, "I Could Have Tranced All Night",
            [new(4788, 1402, "Ifrit-Egi"), new(4899, 1403, "Titan-Egi"), new(4900, 1404, "Garuda-Egi")],
            [new(1514, 1640, "Y'mhitra the Learned"), new(4833, 3881, "Dancing Wolf")]),
        new(148, 968, "A Flare for the Dramatic",
            [new(4834, 3882, "Ascian of the Twelfth Chalice", true), new(4835, 3883, "Ascian of the Twelfth Sword"), new(4836, 3884, "Ascian of the Twelfth Staff"), new(4837, 3885, "Ascian of the Twelfth Pentacle")],
            [new(1514, 1640, "Y'mhitra the Learned"), new(4833, 3881, "Dancing Wolf")]),
        new(84, 358, "The Consequences of Anger",
            [new(1522, 1650, "tonberry wanderer", true), new(3583, 3230, "poison slime")],
            [new(1520, 1531, "Alka Zolka the Thinker")]),
        new(85, 360, "The Beast Within",
            [new(1528, 1650, "tonberry wanderer", true), new(1528, 1650, "tonberry wanderer"), new(1528, 1650, "tonberry wanderer")],
            [new(1520, 2147, "Alka Zolka the Slayer")]),
        new(135, 940, "Forward, the Royal Marines",
            [new(4260, 4163, "Bitoso", true), new(4268, 4170, "voidsent discarnate")],
            [new(4261, 4164, "Captain Alka Zolka"), new(4264, 4167, "Surito Carito the Strategist")]),
        new(143, 980, "Fortune Favors the Bole",
            [new(4587, 4248, "bandit leader", true), new(4585, 4247, "Rathefrost bandit"), new(4585, 4247, "Rathefrost bandit")],
            [new(4307, 3860, "Leveva Heavensreader")]),
        new(144, 983, "Slings and Arrows",
            [new(4773, 3866, "Serpent Reavest fin"), new(4774, 3867, "Serpent Reavest fang"), new(4775, 3868, "Serpent Reavest claw"), new(4776, 3869, "Serpent Reavest tail")],
            [new(4307, 3860, "Leveva Heavensreader"), new(4308, 3861, "Quimperain Evertrue")]),
        new(119, 986, "Spearheading Initiatives",
            [new(4601, 4250, "false Temple Knight banneret", true), new(4602, 4251, "false Temple Knight heavy infantry"), new(4600, 4249, "false Temple Knight chirurgeon")],
            [new(4307, 3860, "Leveva Heavensreader")]),
        new(141, 989, "The Hands of Fate",
            [new(4708, 3871, "Sevestre", true), new(4709, 3872, "Bibliothec binder"), new(4710, 3873, "Bibliothec cataloger")],
            [new(4307, 3860, "Leveva Heavensreader"), new(4308, 3861, "Quimperain Evertrue"), new(4599, 3870, "Jannequinard the Succedent")]),
        new(195, 2100, "The Soul of Temperance",
            [new(10666, 8395, "Sophrosyne", true)],
            [new(10665, 8396, "Giott the Aleforged")])
    ];

    // The entries a Pre can belong to: quest battles and solo duties.
    internal static readonly QuestRoster[] Mains = [.. All, .. QuestBattleCatalog.Rosters, .. FieldBattle.All.Select(f => f.Roster)];

    internal static readonly QuestRoster[] Profiles = [.. All, .. DutyBattle.All.Select(d => d.Roster), .. FieldBattle.All.Select(f => f.Roster),
        .. DutyBattle.Intermediate.Select(d => d.Roster), .. QuestBattleCatalog.Rosters, .. PreBattle.All.Select(p => p.Roster)];

    internal static QuestRoster? Resolve(uint battle, uint cut)
        => Array.Find(Profiles, r => r.Battle == battle && r.Cut == cut);
}

internal enum ReplayStep { Wait, CloseJournal, Launch, Cancel }

// One handoff per explicit request. A skip also runs the game's PostCutScene task.
internal sealed class QuestBattleFlow(uint expected, long started)
{
    private bool played, cleaned, closing, done;
    private long deadline = started + 15000;
    private long readySince = -1;
    internal bool Closing => closing;

    internal ReplayStep Advance(long now, uint cut, bool post, bool watching, bool menu, bool ready)
    {
        if (done) return ReplayStep.Wait;
        if (now >= deadline || (cut != 0 && (cut != expected || closing)))
        {
            done = true;
            return ReplayStep.Cancel;
        }
        if (!played && cut == expected && watching)
        {
            played = true;
            deadline = now + 900000;
        }
        if (!played) return ReplayStep.Wait;
        if (post) cleaned = true;
        if (cut != 0 || watching || post)
        {
            readySince = -1;
            return ReplayStep.Wait;
        }
        if (!closing)
        {
            if (!menu) return ReplayStep.Wait;
            if (!cleaned) { done = true; return ReplayStep.Cancel; }
            closing = true;
            deadline = now + 15000;
            return ReplayStep.CloseJournal;
        }
        if (menu || !ready) readySince = -1;
        else if (readySince < 0) readySince = now;
        else if (now - readySince >= 750)
        {
            done = true;
            return ReplayStep.Launch;
        }
        return ReplayStep.Wait;
    }
}
