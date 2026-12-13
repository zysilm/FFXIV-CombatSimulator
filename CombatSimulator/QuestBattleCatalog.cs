using System.Collections.Generic;

namespace CombatSimulator;

// Quest battles added after the first catalogue. Rosters, anchors and landing points are
// derived from game data and re-checked by Tests/QuestBattle against the installed game.
internal static class QuestBattleCatalog
{
    // QuestBattle sheet rows, one per quest. Actors come from the battle layout where the
    // client has it; later rows name them in the quest text and battle script keys.
    internal static readonly QuestRoster[] Rosters =
    [
        new(4, 0, "Homecoming",
            [new(539, 598, "Leih Aliapoh", true), new(1428, 602, "hunting falcon")],
            []),
        new(6, 0, "Violators Will Be Shot",
            [new(1451, 597, "Nezul Cattlan the Violator", true), new(1426, 193, "Ixali lostwing"), new(1427, 194, "Ixali slowbeak"), new(1453, 192, "Ixali dulltalon")],
            [new(1454, 517, "Miraudont the Madder")]),
        new(7, 0, "A Dangerous Proposition",
            [new(543, 608, "alpha wolf", true), new(1433, 212, "pack wolf")],
            [new(1638, 614, "Foulques of the Mist")]),
        new(14, 0, "Leia's Legacy",
            [new(152, 185, "Janremi Blackheart", true), new(153, 186, "hedge knight"), new(154, 186, "hedge knight")],
            [new(932, 752, "Kuplu Kopo")]),
        new(22, 0, "On Holy Ground",
            [new(640, 698, "Zana Lyehga", true)],
            []),
        new(24, 0, "Victory in Peril",
            [new(934, 811, "Ahtzapfyn the Absorbed", true), new(935, 812, "silent lackey"), new(940, 817, "silent lackey"), new(937, 814, "Mamool Ja mercenary head")],
            [new(938, 815, "Storm Captain Ghimthota Sthalmoenwyn"), new(939, 816, "Storm Private C'nangho Enah")]),
        new(27, 0, "Bleeder of the Pack",
            [new(1394, 967, "Moraby hedgemole", true), new(1000, 838, "able-bodied ambusher"), new(1001, 839, "nameless attacker"), new(1002, 1314, "someone familiar")],
            [new(999, 824, "Solkwyb the Enlightened")]),
        new(32, 0, "Star-crossed Rivals",
            [new(698, 828, "Rurukuta Tornstar", true), new(700, 829, "Alacran bloodhound"), new(716, 262, "star marmot"), new(701, 830, "Alacran war hound")],
            [new(699, 823, "Chuchuto Brightstar")]),
        new(39, 0, "Oh Captain, My Captain",
            [new(954, 1381, "Baldewyn Four Yalms", true), new(955, 1380, "Ser Baron von Quiveron IV Esquire"), new(956, 1277, "Brass Blade")],
            [new(953, 1378, "Fufulupa the Unbending")]),
        new(41, 0, "The Threat of Perplexity",
            [new(676, 765, "soulsucker imp", true), new(677, 766, "seemingly ordinary imp")],
            [new(678, 767, "stalwart swordsman")]),
        new(42, 0, "The Hidden Chapter",
            [new(679, 782, "void herald"), new(680, 783, "void dross"), new(671, 781, "void jumper")],
            []),
        new(52, 0, "Pincer Maneuver",
            [new(2059, 1956, "mindful mercenary"), new(2060, 1957, "menacing mercenary"), new(2065, 1958, "Mamool Ja mercenary"), new(2066, 1958, "Mamool Ja mercenary")],
            [new(2061, 1496, "Thubyrgeim the Transpicuous"), new(2063, 1494, "Geissfryn Eveningcalm"), new(2064, 1495, "Aersthota Morningcalm")]),
        new(56, 0, "Like Mother, Like Daughter",
            [new(1683, 1919, "mud pie"), new(1684, 1920, "decaying treant"), new(1685, 1921, "sewer rat"), new(1686, 113, "earth sprite")],
            [new(1688, 1419, "Sister Wulfiue"), new(1689, 1425, "Brother Nolanel"), new(1690, 1426, "Brother Joacin")]),
        new(57, 0, "Brotherly Love",
            [new(1582, 583, "sylvan budnapper", true), new(1584, 69, "sylpheed snarl"), new(1583, 68, "sylpheed sigh"), new(1658, 67, "sylpheed screech")],
            [new(1586, 619, "Yda"), new(1587, 620, "Papalymo")]),
        new(58, 0, "Big Trouble in Little Ala Mhigo",
            [new(1977, 2067, "Lavafang Hemozz Teh", true), new(1978, 253, "Amalj'aa pugilist"), new(1980, 245, "Amalj'aa lancer"), new(1981, 1126, "battle drake")],
            [new(1984, 2071, "Wilred of the Falling Petal"), new(1985, 2072, "strapping lad"), new(1986, 2072, "strapping lad")]),
        new(59, 0, "The Lominsan Way",
            [new(1769, 2073, "Trachtoum Parter of Seas", true), new(1772, 1385, "bomb")],
            []),
        new(60, 0, "In the Eyes of Gods and Men",
            [new(1731, 2076, "Ishgardian heavy infantry", true), new(1735, 1454, "Alderique the Unyielding"), new(1732, 2077, "Temple chirurgeon"), new(1733, 2078, "Ishgardian archer")],
            [new(1739, 2081, "Hourlinet the Devout"), new(1738, 2082, "Haurchefant of the Silver Fuller")]),
        new(61, 0, "The Heretic among Us",
            [new(1747, 2084, "Guillaime", true), new(1746, 2083, "Inquisitor Guillaime"), new(1748, 1293, "wyrmhound"), new(1749, 656, "wyvern")],
            [new(1750, 2085, "Drillemont the Honest"), new(1751, 2086, "House Durendaire knight"), new(1752, 2086, "House Durendaire knight")]),
        new(63, 255, "Fool Me Twice",
            [new(1989, 2088, "5th Cohort sagittarius"), new(1990, 1811, "5th Cohort eques"), new(1991, 1809, "5th Cohort hoplomachus"), new(1988, 2092, "magitek reaper")],
            [new(1987, 1486, "Cid")]),
        new(67, 0, "How to Quit You",
            [new(1588, 1391, "Curious Gorge", true), new(1725, 1863, "restless raptor"), new(1728, 1941, "cliffdiver"), new(1589, 1392, "inner fury")],
            [new(2247, 2185, "Wineport militia captain"), new(1726, 2186, "militia spear"), new(1727, 2186, "militia spear")]),
        new(70, 0, "Brother from Another Mother",
            [new(2068, 1961, "Rabisu", true), new(2069, 1962, "runagate imp"), new(2070, 1963, "Sil'dihn spriggan")],
            []),
        new(73, 0, "The Voidgate Breathes Gloomy",
            [new(1712, 1931, "planebreaker"), new(1715, 1933, "void echo"), new(1714, 1932, "void tyrant")],
            [new(1711, 1453, "269th Order Mendicant Da Za")]),
        new(75, 0, "Seer Folly",
            [new(1674, 11, "banemite", true), new(1678, 130, "lindwurm"), new(1680, 201, "syrphid cloud"), new(1677, 40, "Shroud hare")],
            [new(1675, 1422, "Raya-O-Senna"), new(1676, 1423, "A-Ruhn-Senna")]),
        new(86, 0, "History Repeating",
            [new(1647, 2200, "charmed boatswain"), new(1648, 2199, "charmed lodesman"), new(1649, 2198, "charmed gromet"), new(1632, 1417, "siren")],
            []),
        new(91, 0, "Stifled Screams",
            [new(3400, 3135, "Yellowjacket patrol", true), new(3401, 3136, "arrow-nocking adventurer"), new(3402, 3137, "sword-brandishing adventurer"), new(3399, 3134, "axe-wielding adventurer")],
            [new(3398, 3133, "Captain Jacke")]),
        new(92, 0, "Slave to the Code",
            [new(3408, 3139, "Jolly Merchant lodesman", true), new(3409, 3140, "Jolly Merchant barber"), new(3410, 3141, "Jolly Merchant waister"), new(3412, 3142, "game fowl")],
            [new(3411, 3133, "Captain Jacke")]),
        new(93, 0, "Grinners in the Mist",
            [new(3415, 3143, "Grinning Cur swab", true), new(3416, 3144, "Grinning Cur cutter"), new(3417, 3145, "Grinning Cur carpenter"), new(3418, 3146, "Grinning Cur cannonier")],
            [new(3419, 3133, "Captain Jacke"), new(3420, 3129, "V'kebbe the Stray")]),
        new(94, 0, "Sweet Sorrows",
            [new(3460, 3152, "security mammet"), new(3458, 3150, "sellsword"), new(3459, 3151, "sellsword captain"), new(3516, 3152, "security mammet")],
            [new(3461, 3133, "Captain Jacke")]),
        new(96, 0, "My First Mudra",
            [new(3393, 3164, "Oboro Moonrise", true), new(3392, 3162, "onibi"), new(3391, 3163, "ogama")],
            []),
        new(97, 0, "Once Upon a Time in Doma",
            [new(3474, 3165, "Karasu Redbeak", true), new(3476, 3166, "imperial shadow"), new(3477, 3167, "imperial nightshadow")],
            []),
        new(98, 0, "Ninja Bathin'",
            [new(3479, 3166, "imperial shadow"), new(3478, 3170, "shadow bat"), new(3480, 3167, "imperial nightshadow"), new(3481, 3165, "Karasu Redbeak")],
            []),
        new(101, 0, "The Reason Roaille",
            [new(3506, 3112, "Eline the Razor", true), new(3507, 3113, "7th Cohort centurion"), new(3502, 3110, "7th Cohort hoplomachus"), new(3503, 2120, "7th Cohort eques")],
            []),
        new(102, 0, "Duty and the Beast",
            [new(4337, 1391, "Curious Gorge", true), new(4338, 1392, "inner fury"), new(4340, 1393, "inner rage")],
            []),
        new(103, 934, "And My Axe",
            [new(4145, 4154, "Makara", true), new(4156, 4162, "Zell the Adamantine", true), new(4152, 4158, "floorspine Sahagin"), new(4154, 4160, "floorscale Sahagin")],
            []),
        new(107, 0, "Familiar Faces",
            [new(4203, 4148, "imperial centurion", true), new(4202, 2234, "imperial hoplomachus"), new(4204, 4147, "imperial medicus"), new(4151, 4145, "6th Legion gunship")],
            []),
        new(108, 0, "Sounding Out the Amphitheatre",
            [new(3946, 4141, "Louistiaux of the First Line", true), new(3979, 4116, "wild-eyed swordsman"), new(3980, 4125, "spear-wielding heretic"), new(3981, 4117, "wild-eyed mage")],
            []),
        new(112, 0, "An Illuminati Incident",
            [new(4455, 3761, "king gobtank G-IV"), new(4459, 3599, "goblin tinkerer"), new(4460, 3600, "goblin sharpshooter"), new(4456, 2667, "bomb")],
            []),
        new(113, 0, "Quarantine",
            [new(4331, 4107, "guardian of Nym", true)],
            []),
        new(114, 0, "Destruction in the Name of Justice",
            [new(4332, 4173, "Defiant burn mage", true), new(4333, 4174, "Defiant strike mage"), new(4335, 4175, "deepvoid sludge"), new(4336, 4176, "deepvoid planebreaker")],
            []),
        new(115, 0, "A Journey of Purification",
            [new(4343, 4181, "foaming wolf"), new(4344, 4182, "foaming croc"), new(4346, 445, "stagnant water sprite"), new(4345, 4183, "foaming goobbue")],
            []),
        new(117, 0, "Blood on the Sands",
            [new(4353, 4206, "peckish snipper"), new(4354, 4207, "peckish bell"), new(4355, 4208, "Thing from the Deep")],
            []),
        new(120, 0, "Ewer Right",
            [new(4586, 4247, "Rathefrost bandit", true), new(4585, 4247, "Rathefrost bandit"), new(4587, 4248, "bandit leader"), new(4588, 3863, "arcanima marionette")],
            []),
        new(121, 0, "Feather in the Cap",
            [new(4593, 4253, "Old World mercenary", true), new(4592, 4253, "Old World mercenary"), new(4595, 3858, "Celie the Pursuant"), new(4594, 4253, "Old World mercenary")],
            []),
        new(122, 0, "When Gnaths Cry",
            [new(4572, 4316, "Gnath low patron", true), new(4573, 4317, "patronguard steeldrone"), new(4574, 4318, "patronguard firedrone"), new(4575, 4319, "reinforcement steeldrone")],
            []),
        new(123, 0, "Against the Shadow",
            [new(4565, 4226, "O'tchakha of the Endless Day", true), new(4566, 4227, "D'zentsa of the Endless Night")],
            []),
        new(124, 0, "Ninja Assassin",
            [new(4579, 4243, "Redway the Relinquished", true), new(4578, 4241, "imperial deserter"), new(4581, 3170, "shadow bat")],
            []),
        new(127, 0, "Master of Marksmanship",
            [new(4839, 4192, "Rostnsthal the Reborn", true), new(4288, 398, "highland condor"), new(4289, 106, "coeurl"), new(4296, 407, "ringtail")],
            []),
        new(128, 0, "Securing the Locks",
            [new(4321, 4200, "unstoppable wyvern"), new(4322, 4201, "unstoppable aevis"), new(4323, 4202, "unstoppable dragonfly"), new(4324, 1440, "Svara")],
            []),
        new(129, 0, "The Power of a Tourney",
            [new(4702, 4219, "Hardheel Marcheterre", true), new(4703, 4215, "Rochedalaix of the Van"), new(4698, 4218, "House Dzemael knight"), new(4697, 2086, "House Durendaire knight")],
            []),
        new(134, 0, "Hands of Healing",
            [new(4236, 4185, "zombie dragon"), new(4239, 4187, "soulless knight"), new(4254, 4188, "soulless page")],
            [new(4255, 1422, "Raya-O-Senna"), new(4256, 1423, "A-Ruhn-Senna"), new(4237, 4184, "Eschiva the Aetherial")]),
        new(136, 0, "Heroic Reprise",
            [new(4718, 1724, "Gore Horde lancer", true), new(4719, 4260, "Gore Horde thaumaturge"), new(4721, 4262, "Gore Horde battle drake"), new(4720, 4261, "Bloodshower Atabb Chah")],
            []),
        new(137, 0, "Declaration of Blood",
            [new(4727, 4267, "Yoyoroon Softhands", true), new(4725, 4265, "Qiqirn eggcandler"), new(4726, 4266, "Qiqirn yolkshaker")],
            []),
        new(138, 0, "Kindred Spirits",
            [new(4732, 4323, "well-trained Temple Knight", true), new(4729, 4322, "Temple Knight heavy infantry"), new(4730, 3318, "Ishgardian light infantry"), new(4731, 3317, "Ishgardian archer")],
            []),
        new(140, 0, "Big Sollerets to Fill",
            [new(4561, 4232, "Death's Embrace controller", true), new(4559, 1893, "Death's Embrace executioner"), new(4560, 1895, "Death's Embrace assassin")],
            []),
        new(142, 0, "Dragoon's Fate",
            [new(4281, 4190, "Graoully", true), new(4282, 4190, "Graoully")],
            [new(4283, 4191, "Heustienne Truethrust")]),
        new(145, 0, "Ishgardian Justice",
            [new(4647, 2076, "Ishgardian heavy infantry", true), new(4646, 2080, "Temple banneret"), new(4645, 2077, "Temple chirurgeon"), new(4648, 4258, "pernicious Temple Knight")],
            []),
        new(150, 0, "As Goes Light, So Goes Darkness",
            [new(5258, 3841, "Vault ostiary", true), new(5262, 3842, "Vault friar"), new(5261, 4401, "Vault auditor"), new(5263, 3842, "Vault friar")],
            [new(5271, 4595, "Aymeric the Blue"), new(5272, 4596, "Artoirel Ironbone"), new(5270, 713, "Thancred")]),
        new(151, 0, "A Beacon for Bad Things",
            [new(6573, 6019, "aether-starved imp"), new(6571, 6017, "aether-starved vodoriga"), new(6572, 6018, "aether-starved gargoyle")],
            [new(6570, 6015, "Gatty the Hornless"), new(6569, 6014, "Sanche"), new(6568, 628, "Sylphie Sweetwind")]),
        new(152, 0, "Choices and Paths",
            [new(7092, 5666, "Hewerald Ironaxe", true), new(7090, 6021, "Corpse Brigade bowdancer"), new(7089, 331, "Corpse Brigade knuckledancer"), new(7091, 332, "Corpse Brigade firedancer")],
            []),
        new(157, 0, "Master Musosai",
            [new(7851, 6111, "Musosai", true)],
            []),
        new(168, 0, "One Golem to Rule Them All",
            [new(7295, 5649, "gemstone golem", true), new(7297, 6661, "gemstone golem")],
            [new(7371, 4427, "Zhai'a Nelhah the White Mind"), new(7372, 5648, "Shatotto")]),
        new(171, 0, "An Art for the Living",
            [new(7350, 6709, "High Summoner Sari", true), new(7377, 6696, "summoned minotaur"), new(7381, 6697, "aetherochemical explosive"), new(7385, 6693, "gelling mass")],
            [new(7351, 1640, "Y'mhitra the Learned"), new(7352, 3881, "Dancing Wolf"), new(7353, 6694, "Principia")]),
        new(172, 0, "Release the Hounds",
            [new(7706, 6377, "bandit leader", true)],
            [new(7718, 4144, "the Mongrel"), new(7719, 4192, "Rostnsthal the Reborn"), new(7720, 6367, "Symme")]),
        new(173, 0, "The Mongrel and the Knight",
            [new(1, 6373, "Baroness Melisie", true), new(7790, 6370, "turned inquisitor"), new(7791, 6371, "high-handed knight"), new(7792, 6372, "turned knight")],
            [new(7786, 4144, "the Mongrel"), new(7787, 4192, "Rostnsthal the Reborn"), new(7788, 4204, "Stephanivien Brightsun")]),
        new(174, 0, "One Autumn's Secret",
            [new(7359, 6686, "Nourval of the Branching Path", true), new(7360, 6687, "old guard spear"), new(7361, 6688, "old guard bow")],
            [new(7357, 4236, "Serpent Captain Sanson Smyth"), new(7358, 4237, "Guydelot the Spent")]),
        new(175, 0, "Sweet Dreams Are Made of Peace",
            [new(7465, 6686, "Nourval of the Branching Path", true), new(7466, 6687, "old guard spear"), new(7467, 6688, "old guard bow"), new(7468, 6685, "old guard staff")],
            []),
        new(179, 0, " A Test of Courage",
            [new(8263, 5743, "Red bukan", true), new(8264, 5744, "Red hyoe"), new(8262, 5746, "striped ray"), new(8267, 5746, "striped ray")],
            []),
        new(160, 0, "Rhalgr's Beacon",
            [new(6795, 5950, "Skulls blade", true), new(6796, 5951, "Skulls spear", true)],
            [new(6750, 5659, "Conrad Farsight")]),
        new(167, 0, "The Measure of His Reach",
            [new(7240, 5975, "Hakuro Whitefang", true)],
            [new(7243, 4130, "Alphinaud")]),
        new(177, 0, "A Game of Life and Death",
            [new(7781, 6679, "Zakuro Brightblood", true), new(7782, 6680, "Garnet bounder", true), new(7785, 3165, "Karasu Redbeak", true)],
            [new(7776, 3164, "Oboro Moonrise"), new(7777, 3133, "Captain Jacke"), new(7779, 3138, "Perimu Haurimu Underfoot")]),
        new(184, 0, "In the Dark of Night",
            [new(9516, 7895, "Iseultalon", true)],
            [new(9513, 7896, "Noctis")]),
        new(185, 0, "The Oracle of Light",
            [new(10653, 8374, "Ran'jit", true)],
            []),
        new(188, 0, "Gamboling for Gil",
            [new(10706, 8489, "Ranaa Mihgo", true), new(10707, 8490, "Falsiam warrior", true)],
            [new(10705, 8488, "Nashmeira")]),
    ];

    // Same contract as QuestMapAnchors.Lookup: map to load and a Level row of the battle territory.
    internal static readonly Dictionary<uint, (uint Zone, uint Anchor)> Anchors = new()
    {
        [4] = (148, 3906824),
        [6] = (154, 4358145),
        [7] = (148, 3792905),
        [14] = (148, 2319772),
        [22] = (145, 4065824),
        [24] = (135, 4167378),
        [27] = (135, 4127467),
        [32] = (146, 4082299),
        [39] = (140, 4093947),
        [41] = (140, 4031432),
        [42] = (145, 4035763),
        [52] = (135, 4323251),
        [56] = (153, 4249087),
        [57] = (152, 4255892),
        [58] = (146, 4251863),
        [59] = (135, 4295470),
        [60] = (155, 4287173),
        [61] = (155, 4256804),
        [63] = (156, 4270049),
        [67] = (137, 4273310),
        [70] = (141, 4306250),
        [73] = (153, 4294994),
        [75] = (148, 4293144),
        [86] = (138, 4294343),
        [91] = (138, 5041137),
        [92] = (138, 5039764),
        [93] = (407, 5046389),
        [94] = (137, 5053598),
        [96] = (137, 5032997),
        [97] = (139, 5045776),
        [98] = (138, 5126526),
        [101] = (147, 5069486),
        [102] = (155, 5867445),
        [103] = (138, 5821944),
        [107] = (401, 5862338),
        [108] = (457, 5855526),
        [112] = (399, 5886500),
        [113] = (139, 5874600),
        [114] = (397, 5874296),
        [115] = (155, 5867801),
        [117] = (137, 5868003),
        [120] = (156, 5926960),
        [121] = (398, 5886119),
        [122] = (398, 5886236),
        [123] = (147, 5887413),
        [124] = (135, 5886273),
        [127] = (180, 5895634),
        [128] = (155, 5901097),
        [129] = (155, 5888374),
        [134] = (398, 5922858),
        [136] = (145, 5892088),
        [137] = (135, 5892109),
        [138] = (155, 5892175),
        [140] = (397, 5891815),
        [142] = (397, 5896427),
        [145] = (419, 5909978),
        [150] = (513, 6163030),
        [151] = (612, 6740812),
        [152] = (612, 6866007),
        [157] = (131, 6997801),
        [168] = (673, 6843467),
        [171] = (702, 6894165),
        [172] = (155, 6866621),
        [173] = (418, 6869448),
        [174] = (612, 6895519),
        [175] = (704, 6873897),
        [179] = (613, 7141093),
        [160] = (612, 6797597),
        [167] = (621, 6842663),
        [177] = (613, 6954344),
        [184] = (152, 7798308),
        [185] = (813, 7920335),
        [188] = (137, 7933858),
    };

    internal static bool IsTaskMap(uint battle) => battle is 93 or 108 or 150 or 168 or 171 or 175;

    // InstanceContent type 7. Enemies are the objective targets. A zero Field lands on the
    // duty map itself at a point checked against the navigation mesh.
    internal static readonly FieldBattle[] SoloDuties =
    [
        new(5002, 560, 0, 0, new(0x80000000u | 5002, 0, "A Bloody Reunion",
            [new(5662, 3818, "Regula van Hydrus", true)],
            [new(5669, 4846, "Krile"), new(5670, 4847, "Unukalhai")]), 67824, new(-124.08f, 395.21f, -295.61f)),
        new(5004, 633, 0, 0, new(0x80000000u | 5004, 0, "The Carteneau Flats: Heliodrome",
            [new(6494, 5576, "Grynewaht", true)],
            []), 67894, new(2f, -16f, -188f)),
        new(5006, 705, 0, 0, new(0x80000000u | 5006, 0, "In Thal's Name",
            [new(6988, 6307, "Bartholomew of the Silver Sallet", true), new(6989, 6308, "the Bronze Bull", true), new(6990, 6309, "Ser Handeloup of the One Heart", true)],
            []), 68108, new(-100.57f, 41.16f, 92.45f)),
        new(5009, 708, 0, 0, new(0x80000000u | 5009, 0, "Blood on the Deck",
            [new(7144, 6112, "sham shinobi"), new(7145, 5764, "vanara"), new(7146, 6113, "Adjunct Ostyrgrein", true), new(7149, 6289, "Gurumi Borlumi", true)],
            [new(7148, 6111, "Musosai")]), 68098, new(0.23f, 16.5f, 12.37f)),
        new(5010, 709, 0, 0, new(0x80000000u | 5010, 0, "The Face of True Evil",
            [new(7150, 6111, "Musosai", true)],
            []), 68101, new(-217.26f, 113.38f, -158.31f)),
        new(5011, 710, 0, 0, new(0x80000000u | 5011, 0, "Matsuba Mayhem",
            [new(7154, 6095, "Shiden Skyscream", true), new(7156, 6110, "traitorous Sekiseigumi")],
            [new(7157, 6105, "Makoto the True")]), 68104, new(41.16f, 10.75f, -191.52f)),
        new(5013, 717, 0, 0, new(0x80000000u | 5013, 0, "Curious Gorge Meets His Match",
            [new(7188, 6333, "Dorgono the Bedeviled", true)],
            []), 68436, new(52.23f, 5.25f, 1.29f)),
        new(5015, 718, 0, 0, new(0x80000000u | 5015, 0, "The Heart of the Problem",
            [new(7191, 6321, "Nayaga the Taken", true)],
            []), 68440, new(469.46f, 40.06f, -444.82f)),
        new(5021, 714, 0, 0, new(0x80000000u | 5021, 0, "Dragon Sound",
            [new(7388, 6347, "Faunehm", true)],
            []), 68450, new(4.81f, -0.31f, 265.66f)),
        new(5022, 723, 0, 0, new(0x80000000u | 5022, 0, "When Clans Collide",
            [new(7475, 6338, "Hanzo the Hidden", true), new(7477, 6340, "mirrored Hanzo")],
            []), 68488, new(-174.59f, 1.43f, 767.53f)),
        new(5028, 830, 0, 0, new(0x80000000u | 5028, 0, "A Requiem for Heroes",
            [new(9866, 6039, "Zenos yae Galvus", true)],
            [new(9879, 7867, "Lyse")]), 68721, new(-180.57f, 60f, 77.21f)),
        new(5031, 860, 815, 7935193, new(0x80000000u | 5031, 0, "Coming Clean",
            [new(10653, 8374, "Ran'jit", true)],
            [new(10652, 8917, "Minfilia")]), 69155),
        new(5035, 893, 0, 0, new(0x80000000u | 5035, 0, "Vows of Virtue, Deeds of Cruelty",
            [new(11397, 9189, "Arch Ultima", true)],
            [new(11401, 9190, "Gaius Baelsar")]), 69218, new(240f, -40f, 242.5f)),
        new(5037, 911, 0, 0, new(0x80000000u | 5037, 0, "The Bozja Incident",
            [new(11600, 9331, "altered Bahamut"), new(11620, 9341, "Varis yae Galvus", true)],
            [new(11644, 9348, "Thancred")]), 69372, new(37.1f, -24f, -684.8f)),
        new(5040, 926, 0, 0, new(0x80000000u | 5040, 0, "Sleep Now in Sapphire",
            [new(11770, 9458, "the Sapphire Weapon", true)],
            []), 69431, new(7.31f, 41f, 2.28f)),
        new(5041, 932, 818, 8450259, new(0x80000000u | 5041, 0, "Faded Memories",
            [new(12078, 8258, "Ardbert", true)],
            []), 69311),
        new(5043, 955, 0, 0, new(0x80000000u | 5043, 0, "Fit for a Queen",
            [new(12587, 9902, "Delta Gabriel", true), new(12590, 9905, "Misija", true)],
            []), 69562, new(-0.14f, -50f, 720.75f)),
        new(5044, 977, 0, 0, new(0x80000000u | 5044, 0, "Death Unto Dawn",
            [new(12800, 10034, "Lunar Odin", true), new(12801, 10037, "Lunar Ravana", true), new(12802, 10041, "Lunar Ifrit", true)],
            [new(12771, 9346, "Alphinaud"), new(12775, 10011, "G'raha Tia"), new(12778, 9349, "Urianger")]), 69602, new(2f, -16f, -188f)),
        new(5048, 1016, 0, 0, new(0x80000000u | 5048, 0, "To Calmer Seas",
            [new(13697, 10489, "the Indigo Beast", true)],
            [new(13692, 10485, "Crushing Tide skirmisher")]), 69655, new(-18.23f, 22.64f, 51.03f)),
        new(5050, 1015, 148, 9024851, new(0x80000000u | 5050, 0, "A Path Unveiled",
            [new(13729, 10438, "Gleipnir", true)],
            [new(13733, 10436, "Kan-E-Senna")]), 69643),
        new(5051, 1010, 0, 0, new(0x80000000u | 5051, 0, "A Frosty Reception",
            [new(13894, 10572, "Vergilia van Corculum", true)],
            [new(13859, 10530, "A-Ruhn-Senna"), new(13875, 10557, "Sicard the Last Word"), new(13909, 9348, "Thancred")]), 69919, new(-10.83f, 0.53f, -50.05f)),
        new(5052, 1022, 0, 0, new(0x80000000u | 5052, 0, "Sage's Focus",
            [new(13704, 10730, "Loifa Brighteye", true)],
            []), 69604, new(-7.44f, -349.75f, -4.79f)),
        new(5053, 1020, 0, 0, new(0x80000000u | 5053, 0, "The Harvest Begins",
            [new(13923, 10580, "mired chimera", true)],
            [new(13925, 10582, "Drusilla")]), 69610, new(-144.27f, -4.27f, 145.23f)),
        new(5054, 1018, 0, 0, new(0x80000000u | 5054, 0, "Ever March Heavensward",
            [new(13770, 10337, "Profane Fafnir", true)],
            []), 69667, new(-0.12f, 300f, 13.74f)),
        new(5055, 1021, 0, 0, new(0x80000000u | 5055, 0, "The Killing Art",
            [new(13924, 10581, "Orcus", true)],
            []), 69614, new(0.37f, 0f, 14.11f)),
        new(5056, 1023, 0, 0, new(0x80000000u | 5056, 0, "Life Ephemeral, Path Eternal",
            [new(13764, 10731, "Mahaud Flamehand", true), new(13765, 10732, "Ancel Rockfist", true), new(13766, 10733, "Guildivain of the Tainted Edge", true)],
            []), 69608, new(213.35f, 52.25f, -780.71f)),
        new(5057, 1017, 0, 0, new(0x80000000u | 5057, 0, "Laid to Rest",
            [new(13836, 10647, "Izanami", true)],
            []), 69661, new(-240f, -480f, 8.82f)),
        new(5058, 1019, 0, 0, new(0x80000000u | 5058, 0, "The Gift of Mercy",
            [new(13718, 10341, "Charlet", true)],
            []), 69649, new(109.29f, 118.29f, -758.87f)),
        new(5059, 1051, 0, 0, new(0x80000000u | 5059, 0, "Forlorn Glory",
            [new(14485, 11253, "Nerva yae Galvus", true)],
            [new(14489, 11257, "Merlwyb")]), 70118, new(-300.18f, -175f, 71.14f)),
        new(5060, 1049, 0, 0, new(0x80000000u | 5060, 0, "Cape Westwind",
            [new(14581, 2160, "Rhitahtyn sas Arvina", true)],
            []), 70057, new(-461.61f, 23f, -477.19f)),
        new(5061, 1052, 0, 0, new(0x80000000u | 5061, 0, "Devastation",
            [new(14643, 2143, "Lahabrea", true)],
            []), 70058, new(-694f, -185.5f, 486f)),
        new(5062, 1091, 0, 0, new(0x80000000u | 5062, 0, "Where Everything Begins",
            [new(14771, 11407, "Scarmiglione", true)],
            [new(14784, 11418, "Zero")]), 70130, new(-1.65f, -697.83f, -139.22f)),
        new(5064, 1115, 0, 0, new(0x80000000u | 5064, 0, "Generational Bonding",
            [new(15623, 12045, "Suprae-Lugae", true)],
            [new(15624, 12043, "Hildibrand")]), 70255, new(-298.54f, -175f, 73.79f)),
        new(5065, 1120, 958, 9553377, new(0x80000000u | 5065, 0, "An Unforeseen Bargain",
            [new(15734, 12071, "Andromalius", true)],
            [new(15744, 12077, "Zero")]), 70209),
        new(5067, 1177, 0, 0, new(0x80000000u | 5067, 0, "The Game Is Afoot",
            [new(16439, 12499, "giant colibri", true)],
            []), 70288, new(403.85f, 48f, -22.15f)),
        new(5069, 1212, 1189, 10319745, new(0x80000000u | 5069, 0, "The Feat of the Brotherhood",
            [new(16902, 12734, "Gulool Ja Ja's glory", true)],
            []), 70444),
        new(5070, 1211, 0, 0, new(0x80000000u | 5070, 0, "Taking a Stand",
            [new(16819, 12803, "Bakool Ja Ja", true)],
            []), 70438, new(-524.93f, 29f, -423.96f)),
        new(5071, 1215, 0, 0, new(0x80000000u | 5071, 0, "An Antidote for Anarchy",
            [new(16983, 12743, "Ellerete Venomheart", true)],
            []), 70365, new(113.96f, -2.67f, -20f)),
        new(5072, 1235, 0, 0, new(0x80000000u | 5072, 0, "Fangs of the Viper",
            [new(17056, 12825, "wandering gowrow", true)],
            [new(17055, 12831, "Keshkwa")]), 70385, new(253.95f, 15.31f, 472.42f)),
        new(5073, 1216, 0, 0, new(0x80000000u | 5073, 0, "A Hunter True",
            [new(16894, 12846, "Silvertongue Samidare", true)],
            []), 70371, new(4.81f, -0.31f, 265.66f)),
        new(5074, 1234, 0, 0, new(0x80000000u | 5074, 0, "Somewhere Only She Knows",
            [new(17048, 13037, "Janquetilaque's Portrait", true)],
            []), 70395, new(-0f, 0f, 187f)),
        new(5076, 1217, 0, 0, new(0x80000000u | 5076, 0, "The Mightiest Shield",
            [new(17351, 12923, "Chalteaufite Cravenscreed", true)],
            []), 70377, new(-203.25f, 35f, 72.01f)),
        new(5079, 1236, 0, 0, new(0x80000000u | 5079, 0, "Vengeance of the Viper",
            [new(17063, 12829, "Iq Soq Xmajun", true)],
            []), 70389, new(-410.54f, 0.19f, 747.94f)),
        new(5080, 1214, 401, 10764933, new(0x80000000u | 5080, 0, "Dreams of a New Day",
            [new(17537, 13046, "Leophyne the Unchivalrous", true)],
            [new(17533, 13041, "Tentoawa the Wide Eye"), new(17535, 13043, "Zundu warrior")]), 70359),
        new(5081, 1244, 1190, 11041757, new(0x80000000u | 5081, 0, "The Warmth of Family",
            [new(17976, 13594, "tturuhhetso", true)],
            [new(17961, 13585, "Koana")]), 70785),
        new(5083, 1328, 0, 0, new(0x80000000u | 5083, 0, "Where We Call Home",
            [new(19277, 14360, "greater behemoth", true)],
            [new(19245, 14473, "Y'shtola"), new(19246, 14474, "Sphene")]), 70969, new(263.33f, -115f, -625.65f)),
    ];
}
