using System.Collections.Generic;
using System.Numerics;

namespace CombatSimulator;

internal static class QuestMapAnchors
{
    // Hyperborea 1.0.1.3 checks a nonzero int override, then narrows it to
    // ushort. Explicit zero content skips native InstanceContent setup.
    internal const int NoInstanceContent = 1 << 16;
    internal static bool IsTaskMap(uint battle) => battle is 51 or 53 or 85 or 105 or 106 or 131 or 149 or 180 ||
        QuestBattleCatalog.IsTaskMap(battle);

    // Where the fight itself starts when the anchor's Level row stands elsewhere (the row still names
    // the map and checks it): the main entry's own enemies, found in the battle script.
    internal static Vector3? Landing(uint battle) => battle switch
    {
        12 => new(-315.62f, 21f, 177.08f),
        36 => new(655.08f, 9f, 513.62f),
        38 => new(276f, -19f, -121f),
        65 => new(-487.27f, -3.22f, -262.95f),
        61 => new(-897.77f, 228.5f, -2.85f),
        107 => new(-706f, -36f, 5f),
        111 => new(456f, 157.4f, -548f),
        150 => new(4f, -292f, -100f),
        160 => new(-199.09f, 40.97f, 183.32f),
        // Naadam: the anchor's own point scores 29 of 36; this one, a metre away, 31.
        0x80000000u | 5008 => new(491f, 39f, -453.1f),
        // Notorious Biggs: the anchor's own point scores 23 of 36; ten metres east on the same ledge, 33.
        62 => new(-489.47f, 287.83f, 160.42f),
        // The Key to Victory: the look-out above the Sali Monastery gate, where the Avenger stands.
        158 => new(57.97f, 43.8f, 736.43f),
        // Best Served with Cold Steel and His Forgotten Home: the centre of the scripted arena, where the party appears.
        159 => new(-472.77f, 82.14f, -197.07f),
        178 => new(460.83f, 17.77f, 303.46f),
        // When It Rains: the Ostall Imperative, where the journal scene ends. A-Digging We Will Go: the fifth phase
        // on the road, moved 2 m from its Level row to open floor (30 of 36 on the collision files).
        186 => new(-232.06f, 87.83f, -519.59f),
        192 => new(317.28f, 307.76f, -380.25f),
        // The missing quest battles of the disciples of war and magic and the role quests: the script's own fight range
        // (event range, boss spot or first pack) where the Level row stands elsewhere; each point checked on the collision files.
        13 => new(35f, 10.1f, -15f),
        50 => new(-111.94f, 45.13f, -246.53f),
        54 => new(-510.14f, 6f, 29.18f),
        83 => new(-4.1f, 39.95f, 237.78f),
        153 => new(76.2f, 62.4f, -659.6f),
        154 => new(21.01f, 10.5f, -212.57f),
        156 => new(12.67f, 9.29f, 3.15f),
        161 => new(-530.79f, -17.68f, 48f),
        164 => new(-237.01f, -38.66f, 521.66f),
        169 => new(-384.27f, 40.4f, 484.91f),
        // Duties that are a copy of a field map: the boss arena, not the Level row that starts the quest.
        0x80000000u | 5030 => new(-117.08f, 0.01f, -760.98f),
        0x80000000u | 5033 => new(-440f, -121.68f, -676f),
        0x80000000u | 5034 => new(-247.11f, 10.05f, 688.33f),
        _ => null
    };

    // Quest battles whose event map has no Level row of its own: the anchor is an NPC on the open-world map, and
    // the event map (the one that carries the quest battle) is named here with the NPC's object id.
    internal static (uint EventZone, uint Object)? FieldAnchored(uint battle) => battle switch
    {
        163 => (685, 1020056),
        159 => (670, 1020503),
        178 => (634, 1024989),
        154 => (664, 1021261),
        156 => (667, 1021309),
        164 => (675, 1021442),
        169 => (678, 1019590),
        182 => (760, 2009283),
        187 => (869, 2009948),
        190 => (872, 2010170),
        193 => (865, 1029041),
        194 => (866, 1029121),
        196 => (871, 2010407),
        _ => null
    };

    // Quest battles whose event map has neither a Level row of its own nor a field map of the same background: the
    // event map is the only map, and the point is where the script starts the fight (its boss or arena range).
    internal static (uint Zone, Vector3 Point)? EventOnly(uint battle) => battle switch
    {
        166 => (676, new(377.78f, -39f, -59.8f)),
        170 => (701, new(25.82f, 13.94f, -0.69f)),
        176 => (721, new(199.93f, 44f, -132.5f)),
        _ => null
    };

    internal static (uint Zone, uint Anchor) Lookup(uint battle) => battle switch
    {
        3 => (153, 3876399),
        5 => (153, 3818978),
        10 => (154, 3818817),
        11 => (148, 3986523),
        12 => (148, 3803262),
        15 => (148, 3869510),
        16 => (152, 3986571),
        17 => (153, 3986583),
        18 => (141, 4083828),
        20 => (130, 3993256),
        21 => (140, 4001017),
        23 => (145, 4011005),
        25 => (135, 4074119),
        26 => (138, 4074859),
        28 => (135, 4127473),
        29 => (134, 4082416),
        30 => (141, 4025737),
        31 => (130, 4025411),
        34 => (130, 4025413),
        35 => (134, 4083620),
        36 => (138, 4102986),
        37 => (141, 4077155),
        38 => (141, 4087657),
        40 => (145, 4031150),
        43 => (140, 4031119),
        44 => (130, 4094656),
        45 => (145, 4098710),
        46 => (152, 4103772),
        47 => (140, 4105342),
        48 => (135, 4165250),
        55 => (152, 4248834),
        64 => (156, 4277120),
        65 => (156, 4278207),
        66 => (137, 4332431),
        68 => (146, 4296937),
        69 => (155, 4323599),
        71 => (156, 4269001),
        72 => (155, 4287051),
        74 => (146, 4330432),
        76 => (148, 4290091),
        77 => (154, 4298952),
        78 => (155, 4288585),
        79 => (146, 4300437),
        80 => (154, 4329955),
        81 => (180, 4302448),
        82 => (156, 4302956),
        84 => (139, 4303542),
        89 => (156, 4755206),
        95 => (128, 5073745),
        99 => (137, 5032364),
        100 => (135, 5032398),
        104 => (401, 5886221),
        109 => (418, 5828163),
        110 => (402, 5828149),
        111 => (397, 5908743),
        116 => (397, 5864502),
        118 => (397, 5864505),
        119 => (155, 5877171),
        125 => (397, 5881999),
        126 => (145, 5891455),
        130 => (397, 5905488),
        132 => (146, 5912707),
        133 => (401, 5933330),
        135 => (139, 5887211),
        139 => (397, 5934824),
        141 => (399, 5890464),
        143 => (153, 5898609),
        144 => (128, 5901717),
        146 => (155, 5911873),
        147 => (400, 5912560),
        148 => (399, 5907980),
        155 => (635, 6842088),
        162 => (146, 6796546),
        163 => (614, 6782478),
        181 => (613, 7186209),
        191 => (820, 7959994),
        195 => (814, 7963584),
        51 => (286, 4334920),
        53 => (288, 4262403),
        85 => (329, 4305782),
        105 => (456, 5821915),
        106 => (460, 5856633),
        131 => (490, 5908273),
        149 => (502, 5923525),
        180 => (658, 7236403),
        _ => QuestBattleCatalog.Anchors.GetValueOrDefault(battle)
    };
}
