using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace CombatSimulator;

// ContentFinderCondition.ContentType of the duty: the row ids the game uses.
// Masked Carnivale stages (27) and Variant dungeons (30) are instance content like the others. Save the Queen (29)
// is public content: its Instance is 50000 + PublicContent row * 100 + scene, a number of the simulator only (ContentRow).
internal enum DutyType : byte { Dungeon = 2, Trial = 4, Raid = 5, Carnivale = 27, SaveTheQueen = 29, VariantDungeon = 30 }

// InstanceContent and QuestBattle row IDs overlap. The high bit only belongs
// to the simulator key. Never send it to the game or to Hyperborea.
internal sealed record DutyBattle(uint Instance, uint Journal, uint Zone, uint Anchor,
    uint Cut, string Title, QuestActor[] Bosses, Vector3? LayoutPoint = null)
{
    // Walkable height at the original marker X/Z, checked against the local
    // navigation mesh. Match both zone and marker so a new anchor can't inherit it.
    internal float? LandingY => (Zone, Anchor) switch
    {
        (1043, 4331620) => 72f,
        (841, 8030158) => 301f,
        (898, 8260776) => -205f,
        (970, 8951530) => 55.25f,
        (978, 8957176) => -236f,
        (986, 9020199) => -4f,
        (1167, 10507177) => -118f,
        (1194, 10321573) => -191.75f,
        (1198, 10497693) => 12f,
        // Alexandria's live platform is four metres above the cached mesh.
        (1199, 10407038) => -474f,
        (1266, 11556865) => -190f,
        (1292, 11860920) => 317.25f,
        (368, 4651242) => 349.035f,
        (995 or 996, 9036679) => 0f,
        (1136, 10144148) => 0f,
        (1202, 10407031) => 0f,
        (1270 or 1271, 11556953) => 0f,
        (1307 or 1308, 12118704) => 0f,
        _ => null,
    };

    // The top bit identifies instance content. Bits 16-23 select a fight-only
    // room. Zero preserves existing journal keys and saved final boss profiles.
    internal uint RoomNumber { get; private init; }
    internal uint Key => KeyOf(Instance, RoomNumber);
    // The key of an instance's opening (room 0, its final boss) or of one of its boss rooms.
    internal static uint KeyOf(uint instance, uint room = 0) => instance | 0x80000000u | (room << 16);
    // Set per list below and checked against ContentFinderCondition.ContentType by Tests/QuestBattle.
    internal DutyType Type { get; private init; }
    internal bool Dungeon => Type == DutyType.Dungeon;
    // The quest that opens the duty where its territory does not say (Carnivale stages 26 to 32 stand in the first
    // expansion's territory): the duty has that quest's expansion and is ordered after it.
    internal uint UnlockQuest { get; private init; }
    // The row the duty finder row links to: the instance, or the PublicContent row of Save the Queen.
    internal uint ContentRow => Type == DutyType.SaveTheQueen ? (Instance - 50000) / 100 : Instance;
    // English kind word. Part of saved "[CutScene] <Kind> - <Title>" profile names, so never localized.
    internal string Kind => Type switch
    {
        DutyType.Dungeon => "Dungeon", DutyType.Trial => "Trial", DutyType.VariantDungeon => "Variant Dungeon",
        DutyType.SaveTheQueen => "Save the Queen", DutyType.Carnivale => "Masked Carnivale", _ => "Raid",
    };
    internal QuestRoster Roster => new(Key, RoomNumber == 0 ? Cut : 0, Title, Bosses, []);
    // The title an earlier fight (PreBattle) is listed under. A numbered boss room of a dungeon, trial or raid
    // is named without its boss; everything else keeps its title.
    internal string PreBase => RoomNumber != 0 && Type is DutyType.Dungeon or DutyType.Trial or DutyType.Raid
        ? $"{Openings[Instance].Title} - Boss {RoomNumber}" : Title;

    // One representative encounter per unique journal opening. Anchor is the
    // arena's Level marker, sometimes shared by difficulties on the same layout.
    // Where absent or below ground, use an explicit planmap PopRange position.
    private static readonly DutyBattle[] Dungeons =
    [
        new(4, 7341, 1036, 4217161, 174, "Sastasha",
            [new(417, 1206, "Denn the Orcatoothed", true)]),
        new(2, 7342, 1037, 4217165, 17, "the Tam-Tara Deepcroft",
            [new(76, 73, "Galvanth the Dominator", true)]),
        new(3, 7343, 1038, 4217168, 177, "Copperbell Mines",
            [new(14537, 101, "Gyges the Great", true)]),
        new(7, 7344, 1245, 0, 180, "Halatali",
            [new(17989, 1197, "Tangata", true)], new Vector3(-263.6f, 17.2f, 17.8f)),
        new(1, 7345, 1039, 4321519, 22, "the Thousand Maws of Toto-Rak",
            [new(259, 444, "Graffias", true)]),
        new(6, 7346, 1040, 4321698, 18, "Haukke Manor",
            [new(14504, 422, "Lady Amandine", true)]),
        new(8, 7347, 1041, 4315147, 183, "Brayflox's Longstop",
            [new(14533, 1279, "Aiatar", true)]),
        new(9, 7348, 1267, 0, 304, "the Sunken Temple of Qarn",
            [new(18302, 1570, "adjudicator", true)], new Vector3(215.7f, -4.0f, -0.1f)),
        new(12, 7349, 1303, 0, 310, "Cutter's Cry",
            [new(18688, 1590, "chimera", true)], new Vector3(-179.9f, -0.2f, -171.1f)),
        new(11, 7350, 1042, 4321727, 298, "the Stone Vigil",
            [new(1455, 1680, "Isgebind", true)]),
        new(13, 7351, 1330, 4374660, 313, "Dzemael Darkhold",
            [new(19085, 1396, "Batraal", true)]),
        new(5, 7352, 1331, 5495708, 316, "the Aurum Vale",
            [new(19214, 1532, "Miser's Mistress", true)]),
        new(10, 7353, 159, 5496207, 301, "the Wanderer's Palace",
            [new(884, 1547, "tonberry king", true)]),
        new(15, 7354, 1043, 4331620, 266, "Castrum Meridianum",
            [new(14542, 2118, "Livia sas Junius", true)]),
        new(86, 7355, 1044, 4331625, 279, "the Praetorium",
            [new(14453, 2136, "Gaius van Baelsar", true)]),
        new(14, 7356, 167, 4374654, 307, "Amdapor Keep",
            [new(1484, 1696, "Anantaboga", true)]),
        new(17, 7357, 160, 5497320, 405, "Pharos Sirius",
            [new(2287, 2265, "siren", true)]),
        new(18, 7358, 349, 5496249, 419, "Copperbell Mines (Hard)",
            [new(2386, 2289, "Ouranos", true)]),
        new(19, 7359, 350, 5495775, 422, "Haukke Manor (Hard)",
            [new(2419, 2346, "Halicarnassus", true)]),
        new(22, 7360, 363, 5495836, 493, "the Lost City of Amdapor",
            [new(2684, 2564, "Diabolos", true)]),
        new(21, 7361, 360, 5495664, 496, "Halatali (Hard)",
            [new(2724, 2602, "Mumuepo the Beholden", true), new(2764, 2603, "Narasimha", true)]),
        new(20, 7362, 362, 5495644, 499, "Brayflox's Longstop (Hard)",
            [new(2778, 2547, "gobmachine G-VI", true)]),
        new(23, 7363, 361, 5496268, 565, "Hullbreaker Isle",
            [new(2970, 2904, "kraken", true)]),
        new(24, 7364, 373, 5497329, 571, "the Tam-Tara Deepcroft (Hard)",
            [new(3059, 2860, "Avere Bravearm", true)]),
        new(25, 7365, 365, 5498185, 568, "the Stone Vigil (Hard)",
            [new(3007, 2774, "giruveganaus", true), new(3008, 2774, "giruveganaus", true)]),
        new(27, 7366, 1062, 6113832, 647, "Snowcloak",
            [new(14713, 3044, "Fenrir", true)]),
        new(28, 7367, 387, 5495998, 653, "Sastasha (Hard)",
            [new(3264, 2904, "kraken", true)]),
        new(26, 7368, 367, 6113833, 650, "the Sunken Temple of Qarn (Hard)",
            [new(3349, 3075, "vicegerent to the Warden", true)]),
        new(32, 7369, 1063, 6113829, 736, "the Keeper of the Lake",
            [new(14634, 3374, "Midgardsormr", true)]),
        new(30, 7370, 188, 6113831, 742, "the Wanderer's Palace (Hard)",
            [new(3534, 3095, "Manxome Molaa Ja Ja", true)]),
        new(29, 7371, 189, 6113830, 738, "Amdapor Keep (Hard)",
            [new(3432, 3280, "Ferdiad", true)]),
        new(36, 7432, 1366, 6113814, 912, "the Dusk Vigil",
            [new(3725, 3409, "Opinicus", true)]),
        new(37, 7433, 1064, 6113826, 915, "Sohm Al",
            [new(3734, 3798, "Tioman", true)]),
        new(39, 7434, 1065, 6113834, 837, "the Aery",
            [new(14794, 3458, "Nidhogg", true)]),
        new(34, 7435, 1066, 6113817, 920, "the Vault",
            [new(4182, 3642, "Ser Charibert", true)]),
        new(31, 7436, 1109, 5865395, 923, "the Great Gubal Library",
            [new(3716, 3930, "the Everliving Bibliotaph", true)]),
        new(38, 7437, 1110, 5886373, 926, "the Aetherochemical Research Facility",
            [new(15783, 3823, "Ascian prime", true)]),
        new(33, 7438, 420, 5937937, 928, "Neverreap",
            [new(3971, 3740, "waukkeon", true)]),
        new(35, 7439, 430, 5937271, 931, "the Fractal Continuum",
            [new(4120, 3434, "the Curator", true)]),
        new(41, 7440, 511, 6082973, 1066, "Saint Mocianne's Arboretum",
            [new(5172, 4658, "Belladonna", true)]),
        new(40, 7441, 510, 6082983, 1069, "Pharos Sirius (Hard)",
            [new(5192, 4576, "Progenitor", true)]),
        new(43, 7442, 1111, 6197368, 1112, "the Antitower",
            [new(5378, 4813, "Calcabrina", true)]),
        new(42, 7443, 519, 6653069, 1115, "the Lost City of Amdapor (Hard)",
            [new(5331, 4747, "Kuribu", true)]),
        new(44, 7444, 1112, 6276256, 1238, "Sohr Khai",
            [new(15639, 4954, "Hraesvelgr", true)]),
        new(45, 7445, 557, 6260116, 1241, "Hullbreaker Isle (Hard)",
            [new(5703, 4914, "Mistbeard", true)]),
        new(46, 7446, 1113, 6445578, 1330, "Xelphatol",
            [new(6050, 5272, "Tozol Huatotl", true)]),
        new(47, 7447, 578, 6653071, 1333, "the Great Gubal Library (Hard)",
            [new(5998, 5219, "Strix", true)]),
        new(48, 7448, 1114, 6740372, 1370, "Baelsar's Wall",
            [new(6461, 5564, "the Griffin", true)]),
        new(49, 7449, 617, 6653080, 1373, "Sohm Al (Hard)",
            [new(6424, 5531, "lava scorpion", true)]),
        new(52, 7512, 1142, 6848341, 1541, "the Sirensong Sea",
            [new(6910, 6074, "Lorelei", true)]),
        new(50, 7513, 1367, 7024924, 1544, "Shisui of the Violet Tides",
            [new(6927, 6243, "Shisui Yohi", true)]),
        new(53, 7514, 1143, 6875066, 1547, "Bardam's Mettle",
            [new(6822, 6155, "yol", true)]),
        new(54, 7515, 1144, 6991623, 1550, "Doma Castle",
            [new(7124, 6205, "Hypertuned Grynewaht", true)]),
        new(55, 7516, 1145, 6870943, 1553, "Castrum Abania",
            [new(6830, 6268, "Inferno", true)]),
        new(56, 7517, 1146, 6954796, 1556, "Ala Mhigo",
            [new(7082, 6039, "Zenos yae Galvus", true)]),
        new(57, 7518, 662, 7005085, 1562, "Kugane Castle",
            [new(6776, 6089, "Yojimbo", true)]),
        new(51, 7519, 663, 7005069, 1559, "the Temple of the Fist",
            [new(6998, 6117, "Ivon Coeurlfist", true)]),
        new(58, 7520, 1172, 7074930, 1643, "the Drowned City of Skalla",
            [new(8110, 6910, "Hrodric Poisontongue", true)]),
        new(59, 7521, 742, 7239019, 1711, "Hells' Lid",
            [new(8383, 6996, "Genbu", true)]),
        new(60, 7522, 743, 7238958, 1714, "the Fractal Continuum (Hard)",
            [new(8392, 7058, "the Ultima Beast", true)]),
        new(61, 7523, 768, 7371175, 1794, "the Swallow's Compass",
            [new(8665, 7203, "Qitian Dasheng", true)]),
        new(63, 7524, 1173, 7604054, 1825, "the Burn",
            [new(9265, 7672, "mist dragon", true)]),
        new(62, 7525, 788, 7572082, 1828, "Saint Mocianne's Arboretum (Hard)",
            [new(9259, 7662, "Tokkapchi", true)]),
        new(64, 7526, 1174, 7743821, 1921, "the Ghimlyt Dark",
            [new(9648, 7858, "Annia quo Soranus", true), new(9647, 7857, "Julia quo Soranus", true)]),
        new(72, 7588, 837, 7934299, 2124, "Holminster Switch",
            [new(10124, 8301, "Philia", true)]),
        new(65, 7589, 821, 7935378, 2127, "Dohn Mheg",
            [new(3860, 8146, "Aenc Thon, Lord of the Lengthsome Gait", true)]),
        new(66, 7590, 823, 7943712, 2130, "the Qitana Ravel",
            [new(10161, 8233, "Eros", true)]),
        new(69, 7591, 836, 7935276, 2133, "Malikah's Well",
            [new(9851, 8249, "Storge", true)]),
        new(70, 7592, 822, 7955946, 2136, "Mt. Gulg",
            [new(10190, 8262, "forgiven obscenity", true)]),
        new(67, 7593, 838, 7955953, 2139, "Amaurot",
            [new(10154, 8210, "Therion", true)]),
        new(68, 7594, 840, 8035312, 2142, "the Twinning",
            [new(10245, 8167, "the Tycoon", true)]),
        new(71, 7595, 841, 8030158, 2145, "Akadaemia Anyder",
            [new(10458, 8273, "Quetzalcoatl", true)]),
        new(73, 7596, 884, 8132178, 2220, "the Grand Cosmos",
            [new(11283, 9046, "Lugus", true)]),
        new(74, 7597, 898, 8260776, 2294, "Anamnesis Anyder",
            [new(11519, 9264, "Rukshs Dheem", true)]),
        new(75, 7598, 916, 8371183, 2341, "the Heroes' Gauntlet",
            [new(12029, 9511, "spectral berserker", true)]),
        new(76, 7599, 933, 8538334, 2445, "Matoya's Relict",
            [new(12299, 9741, "mother porxie", true)]),
        new(77, 7600, 938, 8698720, 2549, "Paglth'an",
            [new(12650, 10077, "Lunar Bahamut", true)]),
        new(78, 7649, 952, 8955996, 2732, "the Tower of Zot",
            [new(13297, 10259, "Cinduruva", true), new(13294, 10256, "Minduruva", true), new(13295, 10257, "Sanduruva", true)]),
        new(80, 7650, 969, 8951698, 2735, "the Tower of Babil",
            [new(13309, 10285, "Anima", true)]),
        new(83, 7651, 970, 8951530, 2738, "Vanaspati",
            [new(13291, 10719, "Svarbhanu", true)]),
        new(82, 7652, 974, 8962260, 2741, "Ktisis Hyperboreia",
            [new(13450, 10399, "Hermes", true)]),
        new(81, 7653, 978, 8957176, 2744, "the Aitiascope",
            [new(13422, 10293, "Amon the Undying", true)]),
        new(84, 7654, 973, 8959867, 2747, "the Dead Ends",
            [new(13511, 10316, "Ra-la", true)]),
        new(85, 7655, 976, 9016675, 2750, "Smileton",
            [new(13523, 10336, "the Big Cheese", true)]),
        new(79, 7656, 986, 9020199, 2753, "the Stigma Dreamscape",
            [new(13352, 10404, "Stigma-4", true)]),
        new(87, 7657, 1050, 9159692, 2851, "Alzadaal's Legacy",
            [new(14017, 11238, "Kapikulu", true)]),
        new(88, 7658, 1070, 9328290, 2950, "the Fell Court of Troia",
            [new(14789, 11372, "Scarmiglione", true)]),
        new(89, 7659, 1097, 9564106, 2989, "Lapis Manalis",
            [new(15074, 11995, "Cagnazzo", true)]),
        new(90, 7660, 1126, 9904791, 3107, "the Aetherfont",
            [new(16042, 12334, "Octomammoth", true)]),
        new(91, 7661, 1164, 10110340, 3219, "the Lunar Subterrane",
            [new(16450, 12584, "Durante", true)]),
        new(94, 7726, 1167, 10507177, 3446, "Ihuykatumu",
            [new(16741, 12711, "Apollyon", true)]),
        new(92, 7727, 1193, 10332460, 3449, "Worqor Zormor",
            [new(16735, 12705, "Gurfurlur", true)]),
        new(96, 7728, 1194, 10321573, 3452, "the Skydeep Cenote",
            [new(16839, 12728, "Maulskull", true)]),
        new(97, 7729, 1198, 10497693, 3455, "Vanguard",
            [new(16670, 12752, "Zander the Snakeskinner", true)]),
        new(93, 7730, 1208, 10494567, 3458, "Origenics",
            [new(16765, 12695, "Ambrose the Undeparted", true)]),
        new(95, 7731, 1199, 10407038, 3461, "Alexandria",
            [new(16846, 12729, "Eliminator", true)]),
        new(98, 7732, 1203, 10791634, 3464, "Tender Valley",
            [new(16740, 12709, "greatest serpent of Tural", true)]),
        new(99, 7733, 1204, 10791660, 3467, "The Strayborough Deadwalk",
            [new(16927, 12763, "Träumerei", true)]),
        // x6d6 planmap PopRange 10882555. Level 11041012 sits below the arena.
        new(100, 7734, 1242, 0, 3535, "Yuweyawata Field Station",
            [new(17996, 13610, "Lunipyati", true)], new Vector3(34f, -87.9f, -696.5f)),
        new(101, 7735, 1266, 11556865, 3634, "the Underkeep",
            [new(18318, 13749, "Valia Pira", true)]),
        new(102, 7736, 1292, 11860920, 3726, "the Meso Terminal",
            [new(18622, 13974, "Immortal Remains", true)]),
        new(103, 7737, 1314, 0, 3797, "Mistwake",
            [new(19045, 14288, "thundergust griffin", true)], new Vector3(280.9f, -115.0f, -619.9f)),
        new(104, 7738, 1345, 12533066, 3936, "the Clyteum",
            [new(19496, 14758, "Malphas", true)]),
    ];

    private static readonly DutyBattle[] Trials =
    [
        new(20001, 7392, 1045, 4333228, 86, "the Bowl of Embers",
            [new(207, 1185, "Ifrit", true)]),
        new(20002, 7393, 1046, 4333809, 244, "the Navel",
            [new(246, 1801, "Titan", true)]),
        new(20003, 7394, 1047, 4314041, 252, "the Howling Eye",
            [new(239, 1644, "Garuda", true)]),
        new(20082, 7395, 1048, 9224322, 127, "the Porta Decumana",
            [new(14587, 2137, "the Ultima Weapon", true)]),
        new(20029, 7396, 426, 5652427, 777, "the Chrysalis",
            [new(3649, 3287, "Nabriales", true)]),
        new(20019, 7397, 368, 4651242, 502, "A Relic Reborn: the Chimera",
            [new(1699, 2162, "dhorme chimera", true)]),
        new(20020, 7398, 369, 4651243, 503, "A Relic Reborn: the Hydra",
            [new(1697, 2161, "hydra", true)]),
        new(20021, 7399, 366, 4629512, 512, "Battle on the Big Bridge",
            [new(2823, 2665, "Gilgamesh", true)]),
        new(20026, 7400, 142, 5390295, 645, "the Dragon's Neck",
            [new(3366, 3046, "Typhon", true), new(3367, 3047, "Ultros", true)]),
        new(20030, 7401, 396, 5674988, 766, "Battle in the Big Keep",
            [new(3620, 2665, "Gilgamesh", true), new(3622, 3304, "Enkidu", true)]),
        new(20004, 7402, 292, 6653087, 363, "the Bowl of Embers (Hard)",
            [new(209, 1185, "Ifrit", true)]),
        new(20006, 7403, 294, 6653088, 365, "the Howling Eye (Hard)",
            [new(242, 1644, "Garuda", true)]),
        new(20005, 7404, 293, 6653090, 367, "the Navel (Hard)",
            [new(247, 1801, "Titan", true)]),
        new(20011, 7405, 1067, 6653094, 401, "Thornmarch (Hard)",
            [new(14627, 725, "Good King Moggle Mog XII", true)]),
        new(20017, 7406, 281, 6653095, 470, "the Whorleater (Hard)",
            [new(2663, 2550, "Leviathan", true)]),
        new(20022, 7407, 374, 6653097, 561, "the Striking Tree (Hard)",
            [new(2987, 2832, "Ramuh", true)]),
        new(20024, 7408, 377, 6653101, 622, "the Akh Afah Amphitheatre (Hard)",
            [new(3100, 2994, "Shiva", true)]),
        new(20027, 7409, 394, 5584960, 735, "Urth's Fount",
            [new(3381, 887, "Odin", true)]),
        new(20013, 7410, 348, 4589712, 403, "the Minstrel's Ballad: Ultima's Bane",
            [new(2319, 2137, "the Ultima Weapon", true)]),
        new(20010, 7411, 297, 6229311, 397, "the Howling Eye (Extreme)",
            [new(245, 1644, "Garuda", true)]),
        new(20009, 7412, 296, 6229312, 399, "the Navel (Extreme)",
            [new(248, 1801, "Titan", true)]),
        new(20008, 7413, 295, 6229306, 395, "the Bowl of Embers (Extreme)",
            [new(211, 1185, "Ifrit", true)]),
        new(20012, 7414, 364, 6653094, 514, "Thornmarch (Extreme)",
            [new(236, 2752, "Good King Moggle Mog XII", true)]),
        new(20018, 7415, 359, 6653095, 526, "the Whorleater (Extreme)",
            [new(2695, 2550, "Leviathan", true)]),
        new(20023, 7416, 375, 5473423, 563, "the Striking Tree (Extreme)",
            [new(2990, 2832, "Ramuh", true)]),
        new(20025, 7417, 378, 7022013, 643, "the Akh Afah Amphitheatre (Extreme)",
            [new(3329, 2994, "Shiva", true)]),
        new(20031, 7477, 432, 6653107, 1023, "Thok ast Thok (Hard)",
            [new(3764, 3660, "Ravana", true)]),
        new(20033, 7478, 436, 6653110, 1014, "the Limitless Blue (Hard)",
            [new(3820, 3649, "Bismarck", true)]),
        new(20035, 7479, 437, 5886375, 903, "the Singularity Reactor",
            [new(4211, 3632, "King Thordan", true)]),
        new(20039, 7480, 559, 6351709, 1225, "the Final Steps of Faith",
            [new(5617, 3458, "Nidhogg", true)]),
        new(20037, 7481, 517, 6653115, 1118, "Containment Bay S1T7",
            [new(5346, 4776, "Sephirot", true)]),
        new(20041, 7482, 576, 6653117, 1293, "Containment Bay P1T6",
            [new(6026, 5199, "Sophia", true)]),
        new(20043, 7483, 637, 6653118, 1336, "Containment Bay Z1T9",
            [new(6448, 5567, "Zurvan", true)]),
        new(20034, 7484, 447, 5921913, 1024, "the Limitless Blue (Extreme)",
            [new(3832, 3649, "Bismarck", true)]),
        new(20032, 7485, 446, 5921920, 1017, "Thok ast Thok (Extreme)",
            [new(3765, 3660, "Ravana", true)]),
        new(20036, 7486, 448, 5886375, 1072, "the Minstrel's Ballad: Thordan's Reign",
            [new(5203, 3632, "King Thordan", true)]),
        new(20040, 7487, 566, 6351709, 1227, "the Minstrel's Ballad: Nidhogg's Rage",
            [new(5856, 3458, "Nidhogg", true)]),
        new(20038, 7488, 524, 6653115, 1165, "Containment Bay S1T7 (Extreme)",
            [new(5555, 4776, "Sephirot", true)]),
        new(20042, 7489, 577, 6653117, 1295, "Containment Bay P1T6 (Extreme)",
            [new(6033, 5199, "Sophia", true)]),
        new(20044, 7490, 638, 6653118, 1364, "Containment Bay Z1T9 (Extreme)",
            [new(6550, 5567, "Zurvan", true)]),
        new(20046, 7556, 674, 6843141, 1569, "the Pool of Tribute",
            [new(6903, 6221, "Susano", true)]),
        new(20048, 7557, 719, 6854485, 1565, "Emanation",
            [new(7310, 6385, "Lakshmi", true)]),
        new(20045, 7558, 679, 6954797, 1605, "the Royal Menagerie",
            [new(6531, 5640, "Shinryu", true)]),
        new(20055, 7559, 778, 7396261, 1785, "Castrum Fluminis",
            [new(8720, 7225, "Tsukuyomi", true)]),
        new(20059, 7560, 806, 7693606, 1851, "Kugane Ohashi",
            [new(9728, 7573, "Gilgamesh", true)]),
        new(20053, 7561, 761, 7396227, 1783, "the Great Hunt",
            [new(8489, 7221, "Rathalos", true)]),
        new(20051, 7562, 746, 7239033, 1733, "the Jade Stoa",
            [new(8435, 7092, "Byakko", true)]),
        new(20057, 7563, 810, 7671357, 1831, "Hells' Kier",
            [new(9305, 7702, "Suzaku", true)]),
        new(20060, 7564, 824, 7733265, 1924, "the Wreath of Snakes",
            [new(9708, 7922, "Seiryu", true)]),
        new(20047, 7565, 677, 6843141, 1571, "the Pool of Tribute (Extreme)",
            [new(7068, 6221, "Susano", true)]),
        new(20049, 7566, 720, 6854485, 1567, "Emanation (Extreme)",
            [new(7413, 6385, "Lakshmi", true)]),
        new(20050, 7567, 730, 0, 1649, "the Minstrel's Ballad: Shinryu's Domain",
            [new(8026, 5640, "Shinryu", true)], new Vector3(0.0f, -380.0f, 0.0f)),
        new(20056, 7568, 779, 7396261, 1787, "the Minstrel's Ballad: Tsukuyomi's Pain",
            [new(8721, 7225, "Tsukuyomi", true)]),
        new(20054, 7569, 762, 7396227, 1798, "the Great Hunt (Extreme)",
            [new(8495, 7221, "Rathalos", true)]),
        new(20052, 7570, 758, 7239033, 1735, "the Jade Stoa (Extreme)",
            [new(8439, 7092, "Byakko", true)]),
        new(20058, 7571, 811, 7671357, 1833, "Hells' Kier (Extreme)",
            [new(9316, 7702, "Suzaku", true)]),
        new(20061, 7572, 825, 7733265, 1926, "the Wreath of Snakes (Extreme)",
            [new(9716, 7922, "Seiryu", true)]),
        new(20062, 7629, 845, 7935427, 2150, "the Dancing Plague",
            [new(10211, 8361, "Titania", true)]),
        new(20064, 7630, 846, 7955940, 2154, "the Crown of the Immaculate",
            [new(10494, 8353, "Innocence", true)]),
        new(20066, 7631, 847, 7955930, 2148, "the Dying Gasp",
            [new(10569, 8352, "Hades", true)]),
        new(20068, 7632, 897, 8303147, 2272, "Cinder Drift",
            [new(11484, 9250, "the Ruby Weapon", true)]),
        new(20071, 7633, 922, 8386693, 2339, "the Seat of Sacrifice",
            [new(11725, 9462, "Warrior of Light", true)]),
        new(20073, 7634, 934, 8616793, 2448, "Castrum Marinum",
            [new(12346, 9696, "the Emerald Weapon", true)]),
        new(20075, 7635, 950, 8707367, 2521, "the Cloud Deck",
            [new(13020, 9953, "the Diamond Weapon", true)]),
        new(20063, 7636, 858, 7935427, 2152, "the Dancing Plague (Extreme)",
            [new(10221, 8361, "Titania", true)]),
        new(20065, 7637, 848, 7955940, 2156, "the Crown of the Immaculate (Extreme)",
            [new(10499, 8353, "Innocence", true)]),
        new(20067, 7638, 885, 0, 2223, "the Minstrel's Ballad: Hades's Elegy",
            [new(11292, 8352, "Hades", true)], new Vector3(100.0f, 0.0f, 115.0f)),
        new(20069, 7639, 912, 8303147, 2274, "Cinder Drift (Extreme)",
            [new(11490, 9250, "the Ruby Weapon", true)]),
        new(20070, 7640, 913, 0, 2276, "Memoria Misera (Extreme)",
            [new(11589, 9341, "Varis yae Galvus", true)], new Vector3(35.0f, -24.0f, -674.4f)),
        new(20072, 7641, 923, 8386693, 2351, "the Seat of Sacrifice (Extreme)",
            [new(11741, 9462, "Warrior of Light", true)]),
        new(20074, 7642, 935, 8616793, 2450, "Castrum Marinum (Extreme)",
            [new(12353, 9696, "the Emerald Weapon", true)]),
        new(20076, 7643, 951, 8707367, 2523, "the Cloud Deck (Extreme)",
            [new(13023, 9953, "the Diamond Weapon", true)]),
        new(20080, 7691, 992, 9036730, 2756, "the Dark Inside",
            [new(12876, 10456, "Zodiark", true)]),
        new(20077, 7692, 995, 9036679, 2758, "the Mothercrystal",
            [new(13546, 10453, "Hydaelyn", true)]),
        new(20079, 7693, 997, 8961300, 2760, "the Final Day",
            [new(13555, 10448, "the Endsinger", true)]),
        new(20084, 7694, 1071, 9331572, 2905, "Storm's Crown",
            [new(14798, 10298, "Barbariccia", true)]),
        new(20086, 7695, 1095, 9618774, 2992, "Mount Ordeals",
            [new(15086, 12054, "Rubicante", true)]),
        new(20089, 7696, 1140, 9906952, 3137, "the Voidcast Dais",
            [new(16212, 12365, "Golbez", true)]),
        new(20091, 7697, 1168, 10110461, 3195, "the Abyssal Fracture",
            [new(16462, 12586, "Zeromus", true)]),
        new(20088, 7698, 1136, 10144148, 3141, "the Gilded Araya",
            [new(16539, 12351, "Asura", true)]),
        new(20081, 7699, 993, 9036730, 2762, "the Minstrel's Ballad: Zodiark's Fall",
            [new(12877, 10456, "Zodiark", true)]),
        new(20078, 7700, 996, 9036679, 2764, "the Minstrel's Ballad: Hydaelyn's Call",
            [new(13549, 10453, "Hydaelyn", true)]),
        new(20083, 7701, 998, 8961300, 2856, "the Minstrel's Ballad: Endsinger's Aria",
            [new(14527, 10448, "the Endsinger", true)]),
        new(20085, 7702, 1072, 9331572, 2907, "Storm's Crown (Extreme)",
            [new(14801, 10298, "Barbariccia", true)]),
        new(20087, 7703, 1096, 9618774, 3028, "Mount Ordeals (Extreme)",
            [new(15756, 12054, "Rubicante", true)]),
        new(20090, 7704, 1141, 9906952, 3139, "the Voidcast Dais (Extreme)",
            [new(16215, 12365, "Golbez", true)]),
        new(20092, 7705, 1169, 10110461, 3197, "the Abyssal Fracture (Extreme)",
            [new(16557, 12586, "Zeromus", true)]),
        new(20093, 7769, 1195, 10513036, 3470, "Worqor Lar Dor",
            [new(16661, 12854, "Valigarmanda", true)]),
        new(20096, 7770, 1200, 10416309, 3472, "Everkeep",
            [new(17076, 12882, "Zoraal Ja", true)]),
        new(64013, 7771, 1372, 0, 3970, "Shinryu's Domain (Unreal)",
            [new(19934, 5640, "Shinryu", true)], new Vector3(0.0f, -380.0f, 0.0f)),
        new(20095, 7772, 1202, 10407031, 3474, "the Interphos",
            [new(16832, 13029, "Queen Eternal", true)]),
        new(20100, 7773, 1270, 11556953, 3628, "Recollection",
            [new(18371, 13861, "Zelenia", true)]),
        new(20104, 7774, 1295, 11860918, 3720, "the Ageless Necropolis",
            [new(18699, 14093, "Necron", true)]),
        new(20102, 7775, 1300, 11860889, 3761, "the Windward Wilds",
            [new(18658, 14237, "Guardian Arkveld", true)]),
        new(20106, 7776, 1307, 12118704, 3800, "Hell on Rails",
            [new(18992, 14284, "Doomtrain", true)]),
        new(20108, 7777, 1361, 12532583, 3955, "the Unmaking",
            [new(19897, 14749, "Enuo", true)]),
        new(20094, 7778, 1196, 10513036, 3476, "Worqor Lar Dor (Extreme)",
            [new(16664, 12854, "Valigarmanda", true)]),
        new(20097, 7779, 1201, 10416309, 3478, "Everkeep (Extreme)",
            [new(17077, 12882, "Zoraal Ja", true)]),
        new(20099, 7780, 1243, 0, 3555, "the Minstrel's Ballad: Sphene's Burden",
            [new(18039, 13029, "Queen Eternal", true)], new Vector3(100.0f, -0.0f, 100.0f)),
        new(20101, 7781, 1271, 11556953, 3630, "Recollection (Extreme)",
            [new(18374, 13861, "Zelenia", true)]),
        new(20105, 7782, 1296, 11860918, 3722, "the Minstrel's Ballad: Necron's Embrace",
            [new(18757, 14093, "Necron", true)]),
        new(20103, 7783, 1306, 11860889, 3768, "the Windward Wilds (Extreme)",
            [new(18661, 14237, "Guardian Arkveld", true)]),
        new(20107, 7784, 1308, 12118704, 3802, "Hell on Rails (Extreme)",
            [new(18999, 14284, "Doomtrain", true)]),
        new(20109, 7785, 1362, 12532583, 3957, "the Unmaking (Extreme)",
            [new(19905, 14749, "Enuo", true)]),
    ];

    // Normal raids: one entry per turn (each is its own arena). Alliance raids: the final boss here,
    // earlier bosses in Intermediate. Generated from the game data (round 3, see docs/PROJECT_LOG.md):
    // anchor = the arena's Level marker (type 51) when it stands on the navmesh, otherwise that marker
    // or the planmap "LVD_boss<N>" marker moved onto the cached navmesh. Bosses come from the duty's
    // "Defeat X" objective text or InstanceContent's boss name id; the alliance raids marked "named by hand" name none in
    // the client, so their boss names were supplied by hand and resolved to ids through BNpcName.
    // Savage turns share the normal turn's arena and boss and are not listed.
    // "Round 4" entries (here and in Intermediate) are reviewed picks from a wider planmap layer
    // classification (mboss/middleboss/boss layers, arena walls, PC PopRanges): the probe's "emit" mode
    // printed them from round4\emit.tsv, landing points moved onto the cached navmesh the same way.
    private static readonly DutyBattle[] Raids =
    [
        // Raids added from the full list (2026-12-19). Landing points are checked on the game's collision files
        // (Tests/QuestBattle, 30 of 36 probes or more), not on the navmesh cache, which most of these maps lack.
        // Level 4501008 collision 36/36; bosses: objective text
        new(30001, 7372, 174, 4501008, 409, "the Labyrinth of the Ancients",
            [new(2360, 732, "Phlegethon", true)]),
        // Level 4797420 score 36; bosses: objective text
        new(30011, 7373, 372, 4797420, 550, "Syrcus Tower",
            [new(3035, 2824, "Xande", true)]),
        // Level 5647965 collision 36/36; bosses: objective text
        new(30020, 7374, 151, 5647965, 774, "the World of Darkness",
            [new(3322, 3240, "Cloud of Darkness", true)]),
        // Round 4: planmap LVD_gimmick_boss EventObject moved to floor, score 34; bosses: boss name id
        new(30002, 7375, 241, 0, 375, "the Binding Coil of Bahamut - Turn 1",
            [new(2007, 1466, "Caduceus", true)], new Vector3(-24f, 0.46f, -402.1f)),
        // Round 4: planmap LVD_BNPC_boss_07 PopRange moved to floor (boss_01..06 are the node rooms), score 34; bosses: boss name id
        new(30003, 7376, 242, 0, 380, "the Binding Coil of Bahamut - Turn 2",
            [new(2009, 1459, "ADS", true)], new Vector3(6f, -65.75f, 82.6f)),
        // Turn 4 has no boss: the last wave stands in (its largest enemy marked as the boss); no opening scene in the instance data.
        // Arena centre, collision 36/36
        new(30005, 0, 244, 0, 0, "the Binding Coil of Bahamut - Turn 4",
            [new(2020, 1478, "clockwork dreadnaught", true), new(2018, 1477, "clockwork knight"), new(2017, 1475, "clockwork soldier"),
             new(2019, 1476, "spinner-rook"), new(2016, 1474, "clockwork bug")], new Vector3(0f, -0.05f, 0f)),
        // Arena centre, collision 36/36; bosses: boss name id
        new(30006, 7379, 245, 0, 385, "the Binding Coil of Bahamut - Turn 5",
            [new(2021, 1482, "Twintania", true)], new Vector3(-3f, 50.01f, -7f)),
        // planmap boss1 layer, score 36; bosses: boss name id
        new(30007, 7380, 355, 0, 476, "the Second Coil of Bahamut - Turn 1",
            [new(2726, 2609, "rafflesia", true)], new Vector3(-272.64f, 10.41f, 32.57f)),
        // Between the two boss room doors, collision 36/36; bosses: boss name id; no opening scene in the instance data
        new(30008, 0, 356, 0, 0, "the Second Coil of Bahamut - Turn 2",
            [new(2732, 2610, "Melusine", true)], new Vector3(-450f, 800f, 70f)),
        // Centre of the four boss event ranges, collision 36/36; bosses: boss name id
        new(30009, 7382, 357, 0, 485, "the Second Coil of Bahamut - Turn 3",
            [new(2738, 2611, "the Avatar", true)], new Vector3(-2.69f, -506.98f, 105.3f)),
        // Single arena, collision 36/36; bosses: boss name id
        new(30010, 7383, 358, 0, 489, "the Second Coil of Bahamut - Turn 4",
            [new(2742, 2612, "Nael deus Darnus", true)], new Vector3(0f, -0.05f, 0f)),
        // Round 4: planmap LVD_gimmick_Boss PopRange moved to floor, score 36; bosses: boss name id
        new(30016, 7384, 193, 0, 631, "the Final Coil of Bahamut - Turn 1",
            [new(3285, 3192, "Imdugud", true)], new Vector3(0f, 0.04f, -281.1f)),
        // planmap boss1 layer, score 36; bosses: boss name id
        new(30017, 7385, 194, 0, 658, "the Final Coil of Bahamut - Turn 2",
            [new(3289, 3197, "Kaliya", true)], new Vector3(0.01f, -4.75f, 0.75f)),
        // planmap boss1 layer, score 36; bosses: boss name id
        new(30018, 7386, 195, 0, 634, "the Final Coil of Bahamut - Turn 3",
            [new(3295, 3204, "Phoenix", true)], new Vector3(-2f, -53.5f, -160f)),
        // planmap boss1 layer, score 36; bosses: boss name id
        new(30019, 7387, 196, 0, 638, "the Final Coil of Bahamut - Turn 4",
            [new(3304, 3210, "Bahamut Prime", true)], new Vector3(450f, 0f, -2f)),
        // Level 6082936 collision 36/36; bosses: objective text (Echidna 4631/5107 over the humanoid 4632/5108 by judgment)
        new(30029, 7450, 508, 6082936, 1063, "the Void Ark",
            [new(5107, 4631, "Echidna", true)]),
        // Level 6259663 collision 36/36; bosses: objective text
        new(30038, 7451, 556, 6259663, 1207, "the Weeping City of Mhach",
            [new(5729, 4897, "Calofisteri", true)]),
        // BG layer z2r3_bos06 / 'Unwhere' MapRange, collision 36/36; bosses: objective text (the Hollow body)
        new(30047, 7452, 627, 0, 1366, "Dun Scaith",
            [new(6408, 5526, "Diabolos Hollow", true)], new Vector3(350f, -300f, -445f)),
        // Level 5910916 moved to floor, score 36; bosses: boss name id
        new(30021, 7453, 442, 0, 998, "Alexander - The Fist of the Father",
            [new(3776, 3747, "oppressor", true)], new Vector3(-0.04f, -24f, -146.51f)),
        // Level 5910930 collision 36/36; waves, no single boss: the last wave stands in (the gobwidow marked as the boss)
        new(30022, 7454, 443, 5910930, 1001, "Alexander - The Cuff of the Father",
            [new(3851, 3760, "magitek gobwidow G-IX", true), new(3841, 3754, "Gordian hardhelm"), new(3842, 3755, "Gordian hardmind"),
             new(3849, 3758, "boomtype magitek gobwalker G-VII"), new(3850, 3759, "jagd doll")]),
        // Level 5910939 collision 36/36; bosses: boss name id
        new(30023, 7455, 444, 5910939, 1004, "Alexander - The Arm of the Father",
            [new(3934, 3765, "living liquid", true)]),
        // Level 5910941 collision 36/36; bosses: boss name id
        new(30024, 7456, 445, 5910941, 1007, "Alexander - The Burden of the Father",
            [new(3892, 3772, "the Manipulator", true)]),
        // Level 6211078 score 36; bosses: boss name id
        new(30030, 7457, 520, 6211078, 1120, "Alexander - The Fist of the Son",
            [new(5353, 4687, "Ratfinx Twinkledinks", true)]),
        // Level 6211080 score 33; bosses: boss name id
        new(30031, 7458, 521, 6211080, 1123, "Alexander - The Cuff of the Son",
            [new(5409, 4706, "Vortexer", true)]),
        // Level 6211083 score 36; bosses: boss name id
        new(30032, 7459, 522, 6211083, 1126, "Alexander - The Arm of the Son",
            [new(5381, 3376, "Quickthinx Allthoughts", true)]),
        // Level 6211085 score 36; bosses: boss name id
        new(30033, 7460, 523, 6211085, 1129, "Alexander - The Burden of the Son",
            [new(5425, 4708, "Brute Justice", true)]),
        // Level 6446122 moved to floor, score 34; bosses: boss name id
        new(30039, 7461, 580, 0, 1282, "Alexander - The Eyes of the Creator",
            [new(6105, 5170, "Refurbisher 0", true)], new Vector3(10.23f, -250.25f, -249.86f)),
        // Level 6446127 score 30; bosses: boss name id
        new(30040, 7462, 581, 6446127, 1285, "Alexander - The Breath of the Creator",
            [new(6115, 5180, "Lamebrix Strikebocks", true)]),
        // Level 6446129 score 36; bosses: boss name id
        new(30041, 7463, 582, 6446129, 1288, "Alexander - The Heart of the Creator",
            [new(6053, 5186, "Cruise Chaser", true)]),
        // Level 6446130 score 36; bosses: boss name id
        new(30042, 7464, 583, 6446130, 1338, "Alexander - The Soul of the Creator",
            [new(6076, 5193, "Alexander Prime", true)]),
        // Level 7078813 score 36; bosses: objective text
        new(30058, 7527, 734, 7078813, 1646, "the Royal City of Rabanastre",
            [new(8087, 6925, "Argath Thadalfus", true)]),
        // Level 7393809 moved to floor, score 36; bosses: objective text
        new(30068, 7528, 776, 0, 1778, "the Ridorana Lighthouse",
            [new(8787, 7070, "Yiazmat", true)], new Vector3(803.25f, -815.5f, -400.31f)),
        // Level 7747574 score 36; bosses: named by hand
        new(30077, 7529, 826, 7747574, 1918, "the Orbonne Monastery",
            [new(9732, 7657, "Ultima, the High Seraph", true)]),
        // Level 6939113 moved to floor, score 36; bosses: boss name id
        new(30049, 7530, 691, 0, 1579, "Deltascape V1.0",
            [new(6767, 5629, "Alte Roite", true)], new Vector3(0f, 0f, 2f)),
        // Level 6939116 collision 36/36; bosses: boss name id
        new(30050, 7531, 692, 6939116, 1581, "Deltascape V2.0",
            [new(7305, 5631, "Catastrophe", true)]),
        // Level 6939118 moved to floor, score 36; bosses: boss name id
        new(30051, 7532, 693, 0, 1583, "Deltascape V3.0",
            [new(7396, 5633, "Halicarnassus", true)], new Vector3(0f, 0f, 2f)),
        // Level 6939128 collision 36/36; bosses: boss name id (Exdeath, not the later Neo Exdeath)
        new(30052, 7533, 694, 6939128, 1585, "Deltascape V4.0",
            [new(7455, 6052, "Exdeath", true)]),
        // Level 7230768 moved to floor, score 34; bosses: boss name id
        new(30059, 7534, 748, 0, 1717, "Sigmascape V1.0",
            [new(8510, 7127, "Phantom Train", true)], new Vector3(0.14f, 0.25f, 7.85f)),
        // Level 7230780 score 36; bosses: boss name id
        new(30060, 7535, 749, 7230780, 1719, "Sigmascape V2.0",
            [new(8459, 7097, "Demon Chadarnook", true)]),
        // Level 7230790 score 36; bosses: boss name id
        new(30061, 7536, 750, 7230790, 1721, "Sigmascape V3.0",
            [new(8395, 7107, "Guardian", true)]),
        // Level 7230792 score 36; bosses: boss name id
        new(30062, 7537, 751, 7230792, 1723, "Sigmascape V4.0",
            [new(8528, 7131, "Kefka", true)]),
        // Level 7630137 score 36; bosses: boss name id
        new(30069, 7538, 798, 7630137, 1835, "Alphascape V1.0",
            [new(9269, 7691, "Chaos", true)]),
        // Level 7630291 score 36; bosses: boss name id
        new(30070, 7539, 799, 7630291, 1837, "Alphascape V2.0",
            [new(9288, 7641, "Midgardsormr", true)]),
        // Level 7630394 score 36; bosses: boss name id
        new(30071, 7540, 800, 7630394, 1839, "Alphascape V3.0",
            [new(9329, 7695, "Omega", true)]),
        // Level 7848804 score 36; bosses: boss name id
        new(30072, 7541, 801, 7848804, 1841, "Alphascape V4.0",
            [new(9340, 7635, "Omega", true), new(9339, 7633, "Omega-M", true)]),
        // Level 8144740 score 36; bosses: named by hand
        new(30087, 7601, 882, 8144740, 2217, "the Copied Factory",
            [new(11380, 9153, "9S-operated walking fortress", true)]),
        // Level 8372227 score 36; bosses: named by hand
        new(30096, 7602, 917, 8372227, 2372, "the Puppets' Bunker",
            [new(11974, 9644, "Compound 2P", true)]),
        // Level 8688767 score 36; bosses: named by hand
        new(30105, 7603, 966, 8688767, 2513, "the Tower at Paradigm's Breach",
            [new(12688, 9949, "Her Inflorescence", true)]),
        // Level 7935428 score 36; bosses: objective text
        new(30078, 7604, 849, 7935428, 2158, "Eden's Gate: Resurrection",
            [new(9365, 8345, "Eden Prime", true)]),
        // Level 7946212 score 36; bosses: objective text
        new(30082, 7605, 850, 7946212, 2160, "Eden's Gate: Descent",
            [new(10508, 8382, "Voidwalker", true)]),
        // Level 7946217 moved to floor, score 36; bosses: objective text
        new(30080, 7606, 851, 0, 2162, "Eden's Gate: Inundation",
            [new(10603, 8486, "Leviathan", true)], new Vector3(100.01f, 0f, 100.07f)),
        // Level 7946222 score 36; bosses: objective text
        new(30084, 7607, 852, 7946222, 2164, "Eden's Gate: Sepulture",
            [new(10636, 8350, "Titan", true)]),
        // Level 8306875 score 36; bosses: objective text
        new(30088, 7608, 902, 8306875, 2278, "Eden's Verse: Fulmination",
            [new(11522, 9281, "Ramuh", true)]),
        // Level 8306878 score 36; bosses: objective text
        new(30090, 7609, 903, 8306878, 2280, "Eden's Verse: Furor",
            [new(11534, 9287, "Garuda", true), new(11535, 9288, "Ifrit", true)]),
        // Level 8306903 moved to floor, score 34; bosses: objective text
        new(30092, 7610, 904, 0, 2282, "Eden's Verse: Iconoclasm",
            [new(11565, 9298, "the Idol of Darkness", true)], new Vector3(102f, 0f, 98f)),
        // Level 8306907 score 36; bosses: objective text
        new(30094, 7611, 905, 8306907, 2284, "Eden's Verse: Refulgence",
            [new(11627, 9353, "Shiva", true)]),
        // Level 8548041 score 36; bosses: objective text
        new(30097, 7612, 942, 8548041, 2409, "Eden's Promise: Umbra",
            [new(12374, 9764, "Cloud of Darkness", true)]),
        // Level 8548101 score 36; bosses: objective text
        new(30099, 7613, 943, 8548101, 2411, "Eden's Promise: Litany",
            [new(12386, 9769, "Shadowkeeper", true)]),
        // Level 8548181 score 36; bosses: objective text
        new(30101, 7614, 944, 8548181, 2413, "Eden's Promise: Anamorphosis",
            [new(12400, 9707, "Fatebreaker", true)]),
        // Level 8548209 moved to floor, score 36; bosses: objective text
        new(30103, 7615, 945, 0, 2415, "Eden's Promise: Eternity",
            [new(12450, 9832, "Oracle of Darkness", true)], new Vector3(-2f, 75f, -75f)),
        // planmap boss4 layer, score 36; bosses: named by hand
        new(30115, 7662, 1054, 0, 2848, "Aglaia",
            [new(14496, 11286, "Nald'thal", true)], new Vector3(750f, -932f, -750f)),
        // Level 9614763 moved to floor, score 36; bosses: named by hand
        new(30125, 7663, 1118, 0, 3000, "Euphrosyne",
            [new(15728, 12063, "Menphina", true)], new Vector3(800.07f, -950f, 749.65f)),
        // Round 4: planmap Boss4_common MapRange (the Level type 51 marker is 16 m below the floor), score 36; bosses: named by hand
        new(30134, 7664, 1178, 0, 3192, "Thaleia",
            [new(16518, 11301, "Eulogia", true)], new Vector3(945f, -950f, -945f)),
        // Level 8980490 score 36; bosses: objective text
        new(30111, 7665, 1002, 8980490, 2772, "Asphodelos: The First Circle",
            [new(13601, 10345, "Erichthonios", true)]),
        // Level 8980512 score 36; bosses: objective text
        new(30113, 7666, 1004, 8980512, 2774, "Asphodelos: The Second Circle",
            [new(13721, 10348, "hippokampos", true)]),
        // Level 8980513 score 36; bosses: objective text
        new(30109, 7667, 1006, 8980513, 2776, "Asphodelos: The Third Circle",
            [new(13627, 10720, "phoinix", true)]),
        // Level 8980517 score 36; bosses: objective text
        new(30107, 7668, 1008, 8980517, 2778, "Asphodelos: The Fourth Circle",
            [new(13824, 10744, "Hesperos", true)]),
        // Level 9342601 score 36; bosses: objective text
        new(30116, 7669, 1081, 9342601, 2916, "Abyssos: The Fifth Circle",
            [new(14822, 11440, "proto-Carbuncle", true)]),
        // Level 9342625 score 36; bosses: objective text
        new(30120, 7670, 1083, 9342625, 2918, "Abyssos: The Sixth Circle",
            [new(14901, 11381, "Hegemone", true)]),
        // Level 9342652 score 36; bosses: objective text
        new(30118, 7671, 1085, 9342652, 2920, "Abyssos: The Seventh Circle",
            [new(14888, 11374, "Agdistis", true)]),
        // Level 9342201 score 36; bosses: objective text
        new(30122, 7672, 1087, 9342201, 2922, "Abyssos: The Eighth Circle",
            [new(15077, 11402, "Hephaistos", true)]),
        // Level 9830258 moved to floor, score 36; bosses: objective text
        new(30126, 7673, 1147, 0, 3091, "Anabaseios: The Ninth Circle",
            [new(16085, 12369, "Kokytos", true)], new Vector3(100.01f, 0f, 99.93f)),
        // Arena centre, collision 36/36 (the Level row is below the floor); bosses: objective text
        new(30128, 7674, 1149, 0, 3093, "Anabaseios: The Tenth Circle",
            [new(16153, 12354, "Pandæmonium", true)], new Vector3(100f, 0f, 100f)),
        // Level 9830259 moved to floor, score 36; bosses: objective text
        new(30130, 7675, 1151, 0, 3095, "Anabaseios: The Eleventh Circle",
            [new(16108, 12388, "Themis", true)], new Vector3(99.99f, 0f, 100f)),
        // Level 9830260 moved to floor, score 36; bosses: objective text
        new(30132, 7676, 1153, 0, 3097, "Anabaseios: The Twelfth Circle",
            [new(16163, 12377, "Athena", true)], new Vector3(100.03f, 0f, 99.99f)),
        // Level 11004255 score 36; bosses: named by hand
        new(30144, 7739, 1248, 11004255, 3544, "Jeuno: The First Walk",
            [new(18007, 13653, "Shadow Lord", true)]),
        // Level 11829473 collision 36/36; bosses: boss name in the objective text (the Celestial Nexus)
        new(30153, 7740, 1304, 11829473, 3703, "San d'Oria: The Second Walk",
            [new(17935, 14086, "Eald'narche", true)]),
        // Level 12484443 collision 36/36; bosses: the last named boss (the second phase of the final fight)
        new(30163, 7741, 1368, 12484443, 3979, "Windurst: The Third Walk",
            [new(19862, 14730, "Hollow King", true)]),
        // Level 10501251 collision 36/36; bosses: objective text (Copy Cat: the two clones of the opening)
        new(30135, 7742, 1225, 10501251, 3489, "AAC Light-heavyweight M1",
            [new(17052, 12686, "Black Cat", true), new(17053, 13071, "Copy Cat"), new(17053, 13071, "Copy Cat")]),
        // Level 10501272 score 36; bosses: objective text
        new(30137, 7743, 1227, 10501272, 3491, "AAC Light-heavyweight M2",
            [new(16938, 12685, "Honey B. Lovely", true)]),
        // Level 10501287 score 36; bosses: objective text
        new(30139, 7744, 1229, 10501287, 3493, "AAC Light-heavyweight M3",
            [new(17090, 13356, "Brute Bomber", true)]),
        // Level 10501300 score 36; bosses: objective text
        new(30141, 7745, 1231, 10501300, 3495, "AAC Light-heavyweight M4",
            [new(17326, 13058, "Wicked Thunder", true)]),
        // Level 11535230 score 36; bosses: objective text
        new(30145, 7746, 1256, 11535230, 3605, "AAC Cruiserweight M1",
            [new(18358, 13778, "Dancing Green", true)]),
        // Level 11535472 score 36; bosses: objective text
        new(30147, 7747, 1258, 11535472, 3607, "AAC Cruiserweight M2",
            [new(18329, 13822, "Sugar Riot", true)]),
        // Level 11536103 score 36; bosses: objective text
        new(30149, 7748, 1260, 11536103, 3609, "AAC Cruiserweight M3",
            [new(18305, 13756, "Brute Abombinator", true)]),
        // Level 11536150 score 36; bosses: objective text
        new(30151, 7749, 1262, 11536150, 3611, "AAC Cruiserweight M4",
            [new(18210, 13843, "Howling Blade", true)]),
        // Level 12132971 score 36; bosses: objective text
        new(30154, 7750, 1320, 12132971, 3823, "AAC Heavyweight M1",
            [new(19164, 14300, "Vamp Fatale", true)]),
        // Level 12132987 score 36; bosses: objective text
        new(30156, 7751, 1322, 12132987, 3825, "AAC Heavyweight M2",
            [new(19422, 14470, "the Xtremes", true)]),
        // Level 12133358 score 36; bosses: objective text
        new(30158, 7752, 1324, 12133358, 3827, "AAC Heavyweight M3",
            [new(19176, 14305, "the Tyrant", true)]),
        // Level 12133462 score 36; bosses: objective text
        new(30160, 7753, 1326, 12133462, 3829, "AAC Heavyweight M4",
            [new(19191, 14378, "Lindwurm", true)]),
    ];

    // Masked Carnivale stages, Save the Queen fights and Variant dungeon bosses (2026-12-19). Landing points are checked on the
    // game's collision files (Tests/QuestBattle/FieldDuties.cs), not on a navmesh.
    // The Masked Carnivale: one arena (territory 796, centre 100/2/100) for all 32 stages. The stage's enemies are the
    // briefing's list; counts are ours (the client data has none). UnlockQuest is the quest that opens the stage.
    private static DutyBattle Stage(uint number, string name, uint unlockQuest, QuestActor[] enemies)
        => new(35000 + number, 0, 796, 0, 0, $"Stage {number}: {name}", enemies, new Vector3(100f, 2f, 100f)) { UnlockQuest = unlockQuest };

    // A Variant dungeon boss room. The title is final as the list shows it (no "Boss N:"); room 0 is the hidden last boss
    // (the opening entry), rooms 1 to 5 the others, in list order.
    private static DutyBattle VariantRoom(uint instance, uint number, string title, Vector3 point, QuestActor[] bosses)
        => Openings[instance] with { RoomNumber = number, Anchor = 0, LayoutPoint = point, Bosses = bosses, Title = title };

    private static DutyBattle[] Stages() =>
    [
        Stage(1, "All's Well That Starts Well", 68734,
            [new(9661, 8076, "arena slime"), new(9661, 8076, "arena slime"), new(9662, 8077, "arena dullahan")]),
        Stage(2, "Much Ado About Pudding", 68734,
            [new(9665, 8079, "arena gelato"), new(9669, 8083, "arena flan"), new(9667, 8081, "arena licorice")]),
        Stage(3, "Waiting for Golem", 68734,
            [new(9684, 8084, "Zipacna", true)]),
        Stage(4, "Gentlemen Prefer Swords", 68734,
            [new(9685, 8087, "Kreios", true), new(9686, 8088, "arena beetle"), new(9686, 8088, "arena beetle")]),
        Stage(5, "The Threepenny Turtles", 68734,
            [new(9676, 8089, "brotherly gil turtle", true)]),
        Stage(6, "Eye Society", 68734,
            [new(9677, 8090, "arena catoblepas"), new(9984, 8091, "arena mandragora"), new(9984, 8091, "arena mandragora"), new(9678, 8092, "arena eye")]),
        Stage(7, "A Chorus Slime", 68734,
            [new(9990, 8095, "gladiatorial node", true), new(9990, 8095, "gladiatorial node", true), new(9987, 8094, "lava slime"), new(9987, 8094, "lava slime"), new(9987, 8094, "lava slime")]),
        Stage(8, "Bomb-edy of Errors", 68734,
            [new(9995, 8098, "arena Progenitrix", true), new(9994, 8097, "arena snoll"), new(9992, 8140, "arena cherry bomb"), new(9992, 8140, "arena cherry bomb")]),
        Stage(9, "To Kill a Mockingslime", 68734,
            [new(9261, 8099, "Guimauve", true), new(10006, 8083, "arena flan"), new(10006, 8083, "arena flan")]),
        Stage(10, "A Little Knight Music", 68734,
            [new(10007, 8100, "Crom Dubh", true)]),
        Stage(11, "Some Like It Excruciatingly Hot", 68734,
            [new(9981, 8101, "arena gas bomb"), new(9981, 8101, "arena gas bomb"), new(9981, 8101, "arena gas bomb"), new(9981, 8101, "arena gas bomb")]),
        Stage(12, "The Plant-om of the Opera", 68734,
            [new(10011, 8102, "Hydnora", true), new(10010, 8103, "arena roselet"), new(10010, 8103, "arena roselet"), new(10010, 8103, "arena roselet"), new(10010, 8103, "arena roselet")]),
        Stage(13, "Beauty and a Beast", 68734,
            [new(9976, 8107, "Carmilla", true), new(9975, 8106, "arena succubus")]),
        Stage(14, "Blobs in the Woods", 68734,
            [new(10013, 8108, "arena jam"), new(10013, 8108, "arena jam"), new(10013, 8108, "arena jam")]),
        Stage(15, "The Me Nobody Nodes", 68734,
            [new(9977, 8109, "bestial node", true), new(9978, 8110, "arena shabti"), new(9979, 8111, "arena serpent"), new(9979, 8111, "arena serpent")]),
        Stage(16, "Sunset Bull-evard", 68734,
            [new(9972, 8113, "Tikbalang", true), new(9970, 8112, "arena cyclops")]),
        Stage(17, "The Sword of Music", 68734,
            [new(10017, 8087, "Kreios", true), new(10015, 8114, "right claw"), new(10016, 8115, "left claw")]),
        Stage(18, "Midsummer Night's Explosion", 68734,
            [new(10020, 8116, "arena manticore"), new(10020, 8116, "arena manticore"), new(10022, 4916, "firesand keg"), new(10022, 4916, "firesand keg"), new(10022, 4916, "firesand keg")]),
        Stage(19, "On a Clear Day You Can Smell Forever", 68734,
            [new(10024, 8117, "Reflective Rebekkah", true), new(10025, 8118, "hot hip"), new(10025, 8118, "hot hip")]),
        Stage(20, "Miss Typhon", 68734,
            [new(10028, 3046, "Typhon", true), new(10029, 3047, "Ultros", true)]),
        Stage(21, "Chimera on a Hot Tin Roof", 68734,
            [new(10032, 8121, "Apademak", true)]),
        Stage(22, "Here Comes the Boom", 68734,
            [new(9982, 8123, "the Forefather", true), new(9980, 8122, "arena grenade"), new(9980, 8122, "arena grenade"), new(9980, 8122, "arena grenade")]),
        Stage(23, "Behemoths and Broomsticks", 68734,
            [new(10034, 8124, "kronprinz behemoth", true)]),
        Stage(24, "Amazing Technicolor Pit Fiends", 68734,
            [new(10041, 8125, "Epilogi", true), new(10037, 8127, "arena magus"), new(10037, 8127, "arena magus")]),
        Stage(25, "Dirty Rotten Azulmagia", 68734,
            [new(9856, 8129, "Azulmagia", true)]),
        Stage(26, "Papa Mia", 69272,
            [new(11352, 9231, "Papa Humbaba", true), new(11353, 9232, "thunderhead"), new(11353, 9232, "thunderhead")]),
        Stage(27, "Lock up Your Snorters", 69272,
            [new(11512, 3046, "Typhon", true)]),
        Stage(28, "Dangerous When Dead", 69272,
            [new(11474, 9233, "Durinn", true), new(11478, 9237, "undead warrior"), new(11478, 9237, "undead warrior")]),
        Stage(29, "Red, Fraught, and Blue", 69272,
            [new(11357, 9241, "shikigami of the undertow", true), new(11358, 9242, "right hand of the undertow"), new(11359, 9243, "left hand of the undertow")]),
        Stage(30, "The Catch of the Siegfried", 69272,
            [new(11372, 9245, "Siegfried", true), new(11373, 9245, "Siegfried"), new(11374, 9245, "Siegfried"), new(11375, 9245, "Siegfried")]),
        Stage(31, "Anything Gogo's", 69529,
            [new(12535, 9908, "Gogo, Master of Mimicry", true)]),
        Stage(32, "A Golden Opportunity", 70313,
            [new(16295, 12471, "Goldor", true), new(16300, 12472, "gilded crystal"), new(16297, 12475, "gilded golem"), new(16296, 12474, "gilded marionette"), new(16298, 12476, "gilded cyclops")]),
    ];

    // Save the Queen. Instance = 50000 + PublicContent row * 100 + scene (the scene numbers of the field operation's
    // events); Zone = the field operation's territory (920 Southern Front, 975 Zadnor and the Dalriada) or the duty
    // (936 Delubrum Reginae, 937 Savage).
    private static DutyBattle[] Queen() =>
    [
        new(52701, 0, 920, 0, 0, "The Bozjan Southern Front - Kill It with Fire: Peerifool",
            [new(11823, 9391, "Peerifool", true)], new Vector3(-90f, 18f, 700f)),
        new(52702, 0, 920, 0, 0, "The Bozjan Southern Front - The Baying of the Hound(s): Canis Dirus",
            [new(11878, 9394, "Canis Dirus", true)], new Vector3(154f, 14f, 785f)),
        new(52703, 0, 920, 0, 0, "The Bozjan Southern Front - Vigil for the Lost: Vigilia",
            [new(11709, 9396, "Vigilia", true)], new Vector3(451f, 4.09f, 830f)),
        new(52704, 0, 920, 0, 0, "The Bozjan Southern Front - Aces High: Gabriel",
            [new(11703, 9398, "Gabriel", true)], new Vector3(631f, 23f, 687f)),
        new(52705, 0, 920, 0, 0, "The Bozjan Southern Front - The Shadow of Death's Hand: Akbaba",
            [new(11687, 9400, "Akbaba", true)], new Vector3(825f, 15.15f, 640f)),
        new(52706, 0, 920, 0, 0, "The Bozjan Southern Front - The Final Furlong: Spartoi",
            [new(11707, 9405, "Spartoi", true)], new Vector3(644f, 56f, 228f)),
        new(52707, 0, 920, 0, 0, "The Bozjan Southern Front - The Hunt for Red Choctober: Red Comet",
            [new(11880, 9407, "Red Comet", true)], new Vector3(393f, 42f, 268f)),
        new(52708, 0, 920, 0, 0, "The Bozjan Southern Front - Beast of Man: Lyon the Beast King",
            [new(11917, 9409, "Lyon the Beast King", true)], new Vector3(211f, 36.02f, 380f)),
        new(52710, 0, 920, 0, 0, "The Bozjan Southern Front - Patriot Games: Patriot",
            [new(11796, 9417, "Patriot", true)], new Vector3(-240f, 38.9f, 414f)),
        new(52712, 0, 920, 0, 0, "The Bozjan Southern Front - And the Flames Went Higher: Sartauvoir the Inferno",
            [new(11886, 9384, "Sartauvoir the Inferno", true)], new Vector3(-15f, 6f, 145f)),
        new(52713, 0, 920, 0, 0, "The Bozjan Southern Front - Metal Fox Chaos: Dáinsleif",
            [new(11701, 9424, "Dáinsleif", true)], new Vector3(-234f, -0.18f, 262f)),
        new(52715, 0, 920, 0, 0, "The Bozjan Southern Front - Where Strode the Behemoth: Chlevnik",
            [new(11723, 9427, "Chlevnik", true)], new Vector3(231f, 2.52f, 95f)),
        new(52741, 0, 920, 0, 0, "The Battle of Castrum Lacus Litore - Breaching the Front Gate: Brionac",
            [new(11980, 9436, "Brionac", true), new(11987, 9439, "4th Legion helldiver", true)], new Vector3(80f, 230f, -180f)),
        new(52742, 0, 920, 0, 0, "The Battle of Castrum Lacus Litore - Prisoner Rescue: Albeleo the Maleficent",
            [new(12038, 9433, "Albeleo the Maleficent", true), new(12042, 9434, "Albeleo's Hrodvitnir"), new(12039, 9680, "Albeleo's Canis Dirus")], new Vector3(80f, 230.5f, -372f)),
        new(52743, 0, 920, 0, 0, "The Battle of Castrum Lacus Litore - Adrammelech",
            [new(11777, 9442, "Adrammelech", true)], new Vector3(80f, 240f, -606f)),
        new(52744, 0, 920, 0, 0, "The Battle of Castrum Lacus Litore - Beasts of the IVth Legion: Dawon",
            [new(11965, 9452, "Dawon", true), new(11968, 9455, "tamed beetle"), new(11968, 9455, "tamed beetle"), new(11970, 9457, "tamed manticore"), new(11969, 9456, "tamed coeurl")], new Vector3(80f, 254.5f, -809f)),
        new(52745, 0, 920, 0, 0, "The Battle of Castrum Lacus Litore - Beasts of the IVth Legion: Lyon the Beast King",
            [new(11963, 9409, "Lyon the Beast King", true)], new Vector3(80f, 254.5f, -839f)),
        new(53001, 0, 936, 0, 0, "Delubrum Reginae - Trinity Seeker",
            [new(12593, 9834, "trinity seeker", true)], new Vector3(0f, 8f, 279f)),
        new(53002, 0, 936, 0, 0, "Delubrum Reginae - Dahu",
            [new(12454, 9751, "dahu", true)], new Vector3(82f, 12f, 140f)),
        new(53003, 0, 936, 0, 0, "Delubrum Reginae - Queen's Guard",
            [new(12474, 9838, "queen's knight", true), new(12476, 9840, "queen's warrior", true), new(12479, 9843, "queen's soldier", true), new(12481, 9849, "queen's gunner", true)], new Vector3(244f, -86f, -160f)),
        new(53004, 0, 936, 0, 0, "Delubrum Reginae - Bozjan Phantom",
            [new(12460, 9755, "Bozjan phantom", true)], new Vector3(202f, -97f, -374f)),
        new(53005, 0, 936, 0, 0, "Delubrum Reginae - Trinity Avowed",
            [new(12508, 9853, "trinity avowed", true)], new Vector3(-272f, -182f, -78f)),
        new(53006, 0, 936, 0, 0, "Delubrum Reginae - The Queen",
            [new(12555, 9863, "the Queen", true)], new Vector3(-272f, -175f, -415f)),
        new(53107, 0, 937, 0, 0, "Delubrum Reginae - Stygimoloch Warrior",
            [new(12459, 9754, "stygimoloch warrior", true)], new Vector3(-160f, 30f, 80f)),
        new(53319, 0, 975, 0, 0, "Zadnor - The Broken Blade: Hypertuned Dabog",
            [new(12897, 9958, "Hypertuned Dabog", true)], new Vector3(250f, 305.3f, 710f)),
        new(53320, 0, 975, 0, 0, "Zadnor - From Beyond the Grave: 4th-make Shemhazai",
            [new(11829, 9931, "4th-make Shemhazai", true)], new Vector3(-60f, 303.52f, 800f)),
        new(53321, 0, 975, 0, 0, "Zadnor - With Diremite and Main: Hedetet",
            [new(12748, 9969, "Hedetet", true)], new Vector3(-220f, 282.36f, 530f)),
        new(53323, 0, 975, 0, 0, "Zadnor - Head of the Snake: Menenius sas Lanatus",
            [new(12740, 9695, "Menenius sas Lanatus", true)], new Vector3(-810f, 260.3f, 520f)),
        new(53324, 0, 975, 0, 0, "Zadnor - There Would Be Blood: Hanbi",
            [new(12698, 10064, "Hanbi", true)], new Vector3(-390f, 238.7f, 230f)),
        new(53325, 0, 975, 0, 0, "Zadnor - Never Cry Wolf: Hrodvitnir",
            [new(12700, 9941, "Hrodvitnir", true)], new Vector3(-830f, 250.3f, 190f)),
        new(53326, 0, 975, 0, 0, "Zadnor - Time to Burn: 4th-make Belias",
            [new(12744, 9930, "4th-make Belias", true)], new Vector3(-550f, 244.92f, 0f)),
        new(53328, 0, 975, 0, 0, "Zadnor - Worn to a Shadow: alkonost",
            [new(12752, 9973, "alkonost", true), new(12753, 9974, "alkonost's shadow")], new Vector3(-480f, 331.3f, -690f)),
        new(53329, 0, 975, 0, 0, "Zadnor - A Familiar Face: 4th-make Hashmal",
            [new(11730, 9693, "4th-make Hashmal", true)], new Vector3(330f, 300.3f, 390f)),
        new(53330, 0, 975, 0, 0, "Zadnor - Looks to Die For: Ayida",
            [new(12745, 9925, "Ayida", true)], new Vector3(-200f, 301.6f, -580f)),
        new(53331, 0, 975, 0, 0, "Zadnor - Taking the Lyon's Share: Lyon the Beast King",
            [new(12737, 9409, "Lyon the Beast King", true)], new Vector3(50f, 307.6f, -410f)),
        new(53341, 0, 975, 0, 0, "The Dalriada - Breaching the Dalriada: Sartauvoir the Inferno",
            [new(12880, 9384, "Sartauvoir the Inferno", true)], new Vector3(222f, 302f, -600f)),
        new(53342, 0, 975, 0, 0, "The Dalriada - Breaching the Dalriada: 4th Legion blackburn",
            [new(12991, 10212, "4th Legion blackburn", true), new(13000, 10207, "4th Legion augur"), new(13000, 10207, "4th Legion augur"), new(13003, 10204, "tamed alkonost", true)], new Vector3(222f, 302f, -672.5f)),
        new(53343, 0, 975, 0, 0, "The Dalriada - 4th-make Cuchulainn",
            [new(12715, 10004, "4th-make Cuchulainn", true)], new Vector3(650f, -398f, -187f)),
        new(53345, 0, 975, 0, 0, "The Dalriada - Saunion and Dawon the Younger",
            [new(12765, 10192, "saunion", true), new(12766, 10006, "Dawon the Younger", true)], new Vector3(650f, -403f, -640f)),
        new(53346, 0, 975, 0, 0, "The Dalriada - Allagan Harrier: The Diablo Armament",
            [new(12723, 10007, "the Diablo Armament", true)], new Vector3(-720f, -540f, -760f)),
    ];

    private static DutyBattle[] Variants() =>
    [
        new(36001, 0, 1069, 0, 0, "The Sil'dihn Subterrane - Thorne Knight",
            [new(14615, 11419, "Thorne Knight", true)], new Vector3(289f, 24.5f, -214f)),
        new(36002, 0, 1137, 0, 0, "Mount Rokkon - Tsukumogami: Enenra",
            [new(16045, 12393, "Enenra", true)], new Vector3(900f, 90f, -900f)),
        new(36003, 0, 1176, 0, 0, "Aloalo Island - Forgotten Figure: Loquloqui",
            [new(16342, 12636, "Loquloqui", true)], new Vector3(950f, 100f, -860f)),
        new(36004, 0, 1315, 0, 0, "The Merchant's Tale - Deadly Dandan",
            [new(19151, 14475, "Deadly Dandan", true)], new Vector3(435f, -30f, 702f)),
    ];

    private static DutyBattle[] VariantRooms() =>
    [
        VariantRoom(36001, 1, "The Sil'dihn Subterrane - Geryon the Steer", new Vector3(-213f, -32f, 101f),
            [new(14731, 11442, "Geryon the Steer", true)]),
        VariantRoom(36001, 2, "The Sil'dihn Subterrane - Silkie", new Vector3(-335f, -29f, -151f),
            [new(14831, 11369, "silkie", true)]),
        VariantRoom(36001, 3, "The Sil'dihn Subterrane - Shadowcaster Zeless Gah", new Vector3(289f, 33f, -104f),
            [new(14761, 11393, "Shadowcaster Zeless Gah", true)]),
        VariantRoom(36001, 4, "The Sil'dihn Subterrane - Gladiator of Sil'dih", new Vector3(-35f, 21f, -251f),
            [new(14751, 11387, "gladiator of Sil'dih", true)]),
        VariantRoom(36002, 1, "Mount Rokkon - Yozakura the Fleeting", new Vector3(-775f, 41f, 21f),
            [new(16091, 12325, "Yozakura the Fleeting", true), new(16092, 12326, "mirrored Yozakura")]),
        VariantRoom(36002, 2, "Mount Rokkon - Mononoke: Moko the Restless", new Vector3(-700f, -20f, 540f),
            [new(16257, 12357, "Moko the Restless", true)]),
        VariantRoom(36002, 3, "Mount Rokkon - Mononoke: Gorai the Uncaged", new Vector3(741f, 91f, -190f),
            [new(16220, 12373, "Gorai the Uncaged", true)]),
        VariantRoom(36002, 4, "Mount Rokkon - Mononoke: Shishio", new Vector3(-40f, 360f, -300f),
            [new(16192, 12428, "Shishio", true)]),
        VariantRoom(36003, 2, "Aloalo Island - Soul of the South Seas: Ketuduke", new Vector3(-790f, 14f, -372f),
            [new(16529, 12605, "Ketuduke", true), new(16534, 12531, "Zeal-blind Zozone")]),
        VariantRoom(36003, 3, "Aloalo Island - Timeless Guardian: The Lala", new Vector3(135f, 182f, -854f),
            [new(16441, 12639, "lala", true)]),
        VariantRoom(36003, 4, "Aloalo Island - Long-lost Faerie: Statice", new Vector3(650f, 33f, -833f),
            [new(16464, 12506, "Statice", true)]),
        VariantRoom(36004, 1, "The Merchant's Tale - Genie of the Lamp", new Vector3(160f, -38f, 787f),
            [new(18535, 14396, "Genie of the Lamp", true)]),
        VariantRoom(36004, 2, "The Merchant's Tale - Rukhkh", new Vector3(5f, -50f, -530f),
            [new(19157, 14377, "Rukhkh", true)]),
        VariantRoom(36004, 3, "The Merchant's Tale - Pari of Plenty", new Vector3(-760f, -54f, -790f),
            [new(19048, 14274, "Pari of Plenty", true)]),
        VariantRoom(36004, 4, "The Merchant's Tale - Darya the Sea-maid", new Vector3(375f, -30f, 530f),
            [new(19087, 14291, "Darya the Sea-maid", true)]),
        VariantRoom(36004, 5, "The Merchant's Tale - Lone Swordmaster", new Vector3(170f, -16f, -801f),
            [new(19218, 14323, "Lone Swordmaster", true)]),
    ];

    private static DutyBattle[] Of(DutyType type, DutyBattle[] list) => Array.ConvertAll(list, d => d with { Type = type });
    internal static readonly DutyBattle[] All = [.. Of(DutyType.Dungeon, Dungeons), .. Of(DutyType.Trial, Trials), .. Of(DutyType.Raid, Raids),
        .. Of(DutyType.Carnivale, Stages()), .. Of(DutyType.SaveTheQueen, Queen()), .. Of(DutyType.VariantDungeon, Variants())];

    private static readonly Dictionary<uint, DutyBattle> Openings = All.ToDictionary(d => d.Instance);

    // Keep the original Instance and Cut for territory and BGM validation.
    // Only All is indexed by the journal. Intermediate rosters have no replay.
    private static DutyBattle Room(uint instance, uint number, Vector3 point, QuestActor[] bosses)
    {
        var opening = Openings[instance];
        return opening with
        {
            RoomNumber = number, Anchor = 0, LayoutPoint = point, Bosses = bosses,
            Title = $"{opening.Title} - Boss {number}: {string.Join(" & ", bosses.Select(b => b.Name))}",
        };
    }

    // planmap encounter markers, adjusted to a walkable point on the same floor.
    internal static readonly DutyBattle[] Intermediate =
    [
        // Sastasha
        Room(4, 1, new(78.7f, 29.79f, -48.01f), [new(411, 1204, "Chopper", true)]),
        Room(4, 2, new(-18.23f, 22.64f, 51.03f), [new(413, 1382, "Captain Madison", true)]),
        // the Tam-Tara Deepcroft
        Room(2, 1, new(7.87f, 29.82f, -14.71f), [new(567, 455, "void soulcounter", true)]),
        Room(2, 2, new(-15.16f, 23.5f, 29.52f), [new(567, 455, "void soulcounter", true)]),
        // Copperbell Mines
        Room(3, 1, new(43f, -9.75f, -93.56f), [new(14460, 548, "Kottos", true)]),
        Room(3, 2, new(33.25f, -38f, 108.63f), [new(14448, 554, "Ichorous Ire", true)]),
        // Halatali
        Room(7, 1, new(10.4f, 1f, 113.38f), [new(17987, 1194, "Firemane", true)]),
        Room(7, 2, new(-137f, -4.27f, -114.8f), [new(17988, 1196, "thunderclap guivre", true)]),
        // the Thousand Maws of Toto-Rak
        Room(1, 1, new(-116f, -3.91f, 112.12f), [new(270, 442, "Coeurl o' Nine Tails", true)]),
        Room(1, 2, new(-77.41f, -8f, -49.78f), [new(270, 442, "Coeurl o' Nine Tails", true)]),
        // Haukke Manor
        Room(6, 1, new(-11.7f, 0f, -0.01f), [new(272, 423, "manor claviger", true)]),
        Room(6, 2, new(-13.1f, -18.75f, 0.02f), [new(273, 426, "manor jester", true), new(274, 427, "manor steward", true)]),
        // Brayflox's Longstop
        Room(8, 1, new(113.96f, -2.52f, -20f), [new(423, 1280, "great yellow pelican", true)]),
        Room(8, 2, new(-10.62f, 6f, -83.51f), [new(990, 1284, "inferno drake", true)]),
        // Round 4: arena wall b0118 + PC PopRange (LVD_gimmick_01); the rank-6 name next to the inferno drake.
        Room(8, 3, new(-104.6f, -2f, -20.8f), [new(427, 1286, "hellbender", true)]),
        // the Sunken Temple of Qarn
        Room(9, 1, new(-61f, -11.75f, -61f), [new(18298, 1567, "teratotaur", true)]),
        Room(9, 2, new(50f, -48.07f, 14f), [new(18300, 1569, "temple guardian", true)]),
        // Cutter's Cry
        Room(12, 1, new(-19.88f, -9.29f, 206.42f), [new(18683, 1585, "myrmidon princess", true)]),
        Room(12, 2, new(-144.27f, -4.11f, 143.23f), [new(18687, 1589, "giant tunnel worm", true)]),
        // the Stone Vigil
        Room(11, 1, new(0f, 0.25f, 120f), [new(1461, 1677, "Chudo-Yudo", true)]),
        Room(11, 2, new(35.9f, 4f, -80.22f), [new(14535, 1678, "Koshchei", true)]),
        // Dzemael Darkhold
        Room(13, 1, new(39.65f, -14.4f, 73.8f), [new(19082, 1397, "All-seeing Eye", true)]),
        Room(13, 2, new(-94.62f, -30.02f, -33.34f), [new(19083, 1415, "Taulurd", true)]),
        // the Aurum Vale
        Room(5, 1, new(30.97f, -9f, -33.13f), [new(19212, 1534, "Locksmith", true)]),
        Room(5, 2, new(-160.68f, -30.04f, -156.32f), [new(19213, 1533, "Coincounter", true)]),
        // the Wanderer's Palace
        Room(10, 1, new(124.74f, -12f, 117.83f), [new(1052, 1548, "Keeper of Halidom", true)]),
        Room(10, 2, new(42.7f, 0.18f, -216.79f), [new(1053, 1549, "giant bavarois", true)]),
        // Castrum Meridianum
        Room(15, 1, new(22.41f, 70.25f, -45.97f), [new(14538, 557, "the Black Eft", true)]),
        Room(15, 2, new(-10.23f, 70.25f, 41.77f), [new(14541, 2116, "magitek vanguard F-1", true)]),
        // the Praetorium
        Room(86, 1, new(-150.71f, -104f, 0.01f), [new(14450, 2134, "Mark II magitek colossus", true)]),
        Room(86, 2, new(-551.41f, -268f, 220.14f), [new(14451, 2135, "Nero tol Scaeva", true)]),
        // Amdapor Keep
        Room(14, 1, new(-16f, 0.25f, 2f), [new(1488, 1689, "psycheflayer", true)]),
        Room(14, 2, new(200.2f, 22f, -115.77f), [new(643, 1694, "demon wall", true)]),
        // Pharos Sirius
        Room(17, 1, new(42f, 30.25f, -56f), [new(2299, 2259, "Symond the Unsinkable", true)]),
        Room(17, 2, new(0f, 90.29f, 2f), [new(2292, 2261, "zu", true)]),
        // Round 4: arena walls sgvf_w_lvd_b0118 (LVD_Gimmick_01) + PC PopRange; the rank-6 name next to Zu and the siren.
        Room(17, 3, new(-2f, 140.22f, 0f), [new(2328, 2264, "Tyrant", true)]),
        // Copperbell Mines (Hard)
        Room(18, 1, new(48.37f, -8.36f, -147.02f), [new(2375, 2282, "hecatoncheir mastermind", true)]),
        Room(18, 2, new(32.98f, -37.27f, 100.89f), [new(2381, 2285, "Gogmagolem", true)]),
        // Haukke Manor (Hard)
        Room(19, 1, new(-16.51f, 17f, 0.01f), [new(2412, 426, "manor jester", true)]),
        Room(19, 2, new(15.26f, 0f, -0.15f), [new(2415, 2341, "Ash", true)]),
        // the Lost City of Amdapor
        Room(22, 1, new(98.19f, 42.25f, -12.33f), [new(2688, 2556, "decaying gourmand", true)]),
        Room(22, 2, new(-8.62f, 12.25f, 70.14f), [new(2701, 2560, "Arioch", true)]),
        // Halatali (Hard)
        Room(21, 1, new(-59.13f, -10f, -108.35f), [new(2757, 2597, "Pyracmon", true)]),
        Room(21, 2, new(138.29f, 4.75f, 226.57f), [new(2761, 2598, "catoblepas", true)]),
        // Brayflox's Longstop (Hard)
        Room(20, 1, new(111.1f, -2.31f, -33.95f), [new(2791, 2548, "Illuminati commander", true)]),
        Room(20, 2, new(-24.39f, 25.89f, -175.83f), [new(2793, 2549, "magitek vangob G-III", true)]),
        // Hullbreaker Isle
        Room(23, 1, new(220.45f, 65f, -16.62f), [new(2968, 2901, "sasquatch", true)]),
        Room(23, 2, new(-79.28f, 44.32f, -125.27f), [new(2994, 2903, "Sjoorm", true)]),
        // the Tam-Tara Deepcroft (Hard)
        Room(24, 1, new(28.1f, 16.5f, 97.4f), [new(3050, 2852, "Liavinne", true)]),
        Room(24, 2, new(88.01f, 22.25f, -33.07f), [new(3053, 2855, "spare body", true)]),
        // the Stone Vigil (Hard)
        Room(25, 1, new(-48.54f, -3.75f, 25.42f), [new(2998, 2778, "Gorynich", true)]),
        Room(25, 2, new(-0.06f, 4f, -233.8f), [new(3000, 2775, "Cuca Fera", true)]),
        // Snowcloak
        Room(27, 1, new(57.53f, -2.5f, -96.83f), [new(3335, 3038, "Wandil", true)]),
        Room(27, 2, new(-103.91f, 10.55f, -105.5f), [new(14711, 3040, "yeti", true)]),
        // Sastasha (Hard)
        Room(28, 1, new(160.93f, 14.33f, -73.56f), [new(3258, 3014, "Karlabos", true)]),
        Room(28, 2, new(-103.41f, 15.75f, 124.14f), [new(3259, 3015, "Captain Madison", true)]),
        // the Sunken Temple of Qarn (Hard)
        Room(26, 1, new(-35.94f, -50.84f, -1.09f), [new(3284, 3065, "damaged adjudicator", true)]),
        Room(26, 2, new(226.35f, -4f, -0.01f), [new(3348, 3071, "sabotender emperatriz", true)]),
        // the Keeper of the Lake
        Room(32, 1, new(33.16f, 26.5f, -17.07f), [new(14631, 3369, "Einhander", true)]),
        Room(32, 2, new(8.46f, 346.36f, -149.82f), [new(3688, 3373, "magitek gunship", true)]),
        // the Wanderer's Palace (Hard)
        Room(30, 1, new(125.22f, -12f, 117.27f), [new(3530, 3091, "Frumious Koheel Ja", true)]),
        Room(30, 2, new(43.14f, 0.18f, -216.88f), [new(3532, 3093, "Slithy Zolool Ja", true)]),
        // Amdapor Keep (Hard)
        Room(29, 1, new(-124.44f, -2.6f, -12.98f), [new(3424, 3272, "Anchag", true)]),
        Room(29, 2, new(200.43f, 44.19f, -137.61f), [new(3426, 3274, "boogyman", true)]),
        // the Dusk Vigil
        Room(36, 1, new(0.37f, 0f, 14.11f), [new(3721, 3405, "towering oliphant", true)]),
        Room(36, 2, new(191.96f, -8f, -107.39f), [new(3722, 3406, "Ser Yuhelmeric", true)]),
        // Sohm Al
        Room(37, 1, new(-136.25f, 12f, 180.46f), [new(3727, 3791, "Raskovnik", true)]),
        Room(37, 2, new(163.26f, 137.66f, -73.95f), [new(3729, 3793, "Myath", true)]),
        // the Aery
        Room(39, 1, new(342f, 94f, -185.3f), [new(3750, 3452, "Rangda", true)]),
        Room(39, 2, new(30.33f, 60f, 68.46f), [new(14704, 3455, "Gyascutus", true)]),
        // the Vault
        Room(34, 1, new(-9.11f, -291.75f, -99.45f), [new(4177, 3634, "Ser Adelphel", true)]),
        Room(34, 2, new(7.82f, 0f, 72f), [new(4180, 3639, "Ser Grinnaux", true)]),
        // the Great Gubal Library
        Room(31, 1, new(-9.93f, 0f, 0.12f), [new(3714, 3923, "demon tome", true)]),
        Room(31, 2, new(177.79f, -8f, 40.95f), [new(3715, 3925, "Byblos", true)]),
        // the Aetherochemical Research Facility (Boss 3: Igeyorhm and Lahabrea, who merge into Ascian prime)
        Room(38, 1, new(-124.08f, 395.21f, -295.61f), [new(3735, 3818, "Regula van Hydrus", true)]),
        Room(38, 2, new(241.67f, 225.25f, 272.19f), [new(3738, 3821, "Harmachis", true)]),
        Room(38, 3, new(230f, -96.25f, -168.42f), [new(15779, 3822, "Igeyorhm", true), new(15780, 2143, "Lahabrea", true)]),
        // Neverreap
        Room(33, 1, new(55.78f, 38.25f, 221.03f), [new(3947, 3726, "Nunyenunc", true)]),
        Room(33, 2, new(172.04f, 64.13f, -10.5f), [new(3970, 3734, "Canu Vanu", true)]),
        // the Fractal Continuum
        Room(35, 1, new(131.06f, 3.08f, 44.9f), [new(4114, 3428, "phantom ray", true)]),
        Room(35, 2, new(-170.88f, 0.25f, 92.58f), [new(4115, 3429, "minotaur", true)]),
        // Saint Mocianne's Arboretum
        Room(41, 1, new(-14.73f, 3f, -82.11f), [new(5167, 4653, "Rose Garden", true)]),
        Room(41, 2, new(-253.62f, -46f, -134.03f), [new(5170, 4656, "queen hawk", true)]),
        // Pharos Sirius (Hard)
        Room(40, 1, new(0.04f, 90.15f, -8f), [new(5180, 4567, "ghrah luminary", true)]),
        Room(40, 2, new(31.91f, 30.25f, -55.95f), [new(5185, 4571, "8th Order Patriarch Be Gu", true)]),
        // the Antitower
        Room(43, 1, new(-365.02f, 325f, -238.92f), [new(5372, 4805, "Zuro Roggo", true)]),
        Room(43, 2, new(175.86f, -21.75f, 137.41f), [new(15746, 4808, "Ziggy", true)]),
        // the Lost City of Amdapor (Hard)
        Room(42, 1, new(-219.94f, 12f, -279.53f), [new(5327, 4744, "Achamoth", true)]),
        Room(42, 2, new(-272.1f, -278.5f, -223.96f), [new(5329, 4745, "winged lion", true)]),
        // Sohr Khai
        Room(44, 1, new(-400.06f, 8f, -159.03f), [new(5627, 4943, "Chieftain Moglin", true)]),
        Room(44, 2, new(394.22f, 25.5f, 99.61f), [new(5468, 4952, "Poqhiraj", true)]),
        // Hullbreaker Isle (Hard). Room 1 (round 4): planmap LVD_mboss_01 PopRange; objective text "Defeat the Sanguine Sirens".
        Room(45, 1, new(220.2f, 64.92f, 5f), [new(5689, 4907, "Sanguine Sirens targirl", true), new(5691, 4908, "Sanguine Sirens lodeswoman", true), new(5694, 4909, "Sanguine Sirens gunner", true)]),
        Room(45, 2, new(-71.79f, 44.34f, -123.91f), [new(5699, 4911, "Ymir", true)]),
        // Xelphatol
        Room(46, 1, new(-79.2f, 28f, -61.23f), [new(6043, 5265, "Nuzal Hueloc", true)]),
        Room(46, 2, new(232.77f, 113.25f, 26.22f), [new(6047, 5269, "Dotoli Ciloc", true)]),
        // the Great Gubal Library (Hard)
        Room(47, 1, new(-9.93f, 0f, 0.09f), [new(5995, 5218, "liquid flame", true)]),
        Room(47, 2, new(177.78f, -7.75f, 12.88f), [new(5991, 5216, "Demon of the Tome", true)]),
        // Baelsar's Wall
        Room(48, 1, new(-174.06f, 3.06f, 60.56f), [new(6456, 5560, "magitek predator", true)]),
        Room(48, 2, new(106.97f, -299.84f, 0.18f), [new(6458, 5562, "armored weapon", true)]),
        // Sohm Al (Hard)
        Room(49, 1, new(168.4f, 137.54f, 243.5f), [new(6419, 5529, "the Leightonward", true)]),
        Room(49, 2, new(297.52f, 112f, 133.23f), [new(6422, 5530, "Gowrow", true)]),
        // the Sirensong Sea
        Room(52, 1, new(-1.79f, 3f, -228.27f), [new(6907, 6071, "Lugat", true)]),
        Room(52, 2, new(-4.02f, 4.33f, 71.18f), [new(6908, 6072, "the Governor", true)]),
        // Shisui of the Violet Tides
        Room(50, 1, new(0.19f, 18.5f, 79.34f), [new(6924, 6237, "Amikiri", true)]),
        Room(50, 2, new(0.09f, 27.25f, -196.56f), [new(6926, 6241, "Ruby Princess", true)]),
        // Bardam's Mettle
        Room(53, 1, new(4.81f, -0.31f, 265.66f), [new(6814, 6173, "Garula", true)]),
        Room(53, 2, new(-30.78f, -45f, 4.76f), [new(6821, 6180, "hunter of Bardam", true)]),
        // Doma Castle
        Room(54, 1, new(138.04f, 40.75f, 20.69f), [new(7116, 6200, "magitek rearguard", true)]),
        Room(54, 2, new(-227.61f, 45.5f, 130.49f), [new(7120, 6203, "magitek hexadrone", true)]),
        // Castrum Abania
        Room(55, 1, new(-212.91f, -2f, 177.88f), [new(6825, 6263, "magna roader", true)]),
        Room(55, 2, new(10.58f, 14f, 198.27f), [new(6829, 6267, "Number XXIV", true)]),
        // Ala Mhigo
        Room(56, 1, new(-203.25f, 35f, 72.01f), [new(7076, 6037, "magitek scorpion", true)]),
        Room(56, 2, new(249.99f, 106.75f, -58.01f), [new(7078, 6038, "Aulus mal Asina", true)]),
        // Kugane Castle
        Room(57, 1, new(-120.22f, 0.25f, 6.02f), [new(6772, 6085, "zuiko-maru", true)]),
        Room(57, 2, new(279.92f, -90.75f, 39.42f), [new(6774, 6087, "dojun-maru", true)]),
        // the Temple of the Fist
        Room(51, 1, new(423.29f, 65.25f, 452.97f), [new(6997, 6118, "Arbuda", true)]),
        Room(51, 2, new(-249.6f, 296f, -88.41f), [new(6995, 6119, "coeurl sruti", true), new(6996, 6120, "coeurl smriti", true)]),
        // the Drowned City of Skalla
        Room(58, 1, new(-233.07f, -1.91f, 4.11f), [new(8107, 6907, "Kelpie", true)]),
        Room(58, 2, new(101.8f, 9f, 6.06f), [new(8108, 6908, "the Old One", true)]),
        // Hells' Lid
        Room(59, 1, new(-70.27f, -3f, 139.68f), [new(8380, 6994, "Otake-maru", true)]),
        Room(59, 2, new(59.04f, -26f, -108.65f), [new(8381, 6995, "Kamaitachi", true)]),
        // the Fractal Continuum (Hard)
        Room(60, 1, new(-0.01f, 46.75f, -338.08f), [new(8390, 7056, "Motherbit", true)]),
        Room(60, 2, new(-340f, -13.75f, 250f), [new(8388, 7055, "the Ultima Warrior", true)]),
        // the Swallow's Compass
        Room(61, 1, new(-240f, -480f, 8.82f), [new(8662, 7200, "Otengu", true)]),
        Room(61, 2, new(25.82f, 0f, 322.37f), [new(8664, 7202, "Daidarabotchi", true)]),
        // the Burn
        Room(63, 1, new(174.09f, 13f, 185.95f), [new(9241, 7667, "Hedetet", true)]),
        Room(63, 2, new(2f, 34.25f, -70.44f), [new(9130, 7669, "defective drone", true)]),
        // Saint Mocianne's Arboretum (Hard)
        Room(62, 1, new(8.86f, 3f, -86.38f), [new(9263, 7659, "Nullchu", true)]),
        Room(62, 2, new(76.33f, -358.5f, -74.47f), [new(9257, 7660, "Lakhamu", true)]),
        // the Ghimlyt Dark
        Room(64, 1, new(-180.57f, 60f, 77.21f), [new(9690, 7855, "Mark III-B magitek colossus", true)]),
        Room(64, 2, new(134f, 30f, -18.67f), [new(9493, 7856, "Prometheus", true)]),
        // Holminster Switch
        Room(72, 1, new(-15f, 0f, 245f), [new(10122, 8299, "forgiven dissonance", true)]),
        Room(72, 2, new(78f, 0f, -75f), [new(10123, 8300, "Tesleen, the Forgiven", true)]),
        // Dohn Mheg
        Room(65, 1, new(2f, 7.25f, 38.16f), [new(1010, 8141, "Aenc Thon, Lord of the Lingering Gaze", true)]),
        Room(65, 2, new(8.34f, 23.25f, -342.24f), [new(2446, 8143, "Griaule", true)]),
        // the Qitana Ravel
        Room(66, 1, new(2f, 5.5f, 320.12f), [new(10159, 8231, "Lozatl", true)]),
        Room(66, 2, new(61.8f, -21f, -29.65f), [new(10160, 8232, "Batsquatch", true)]),
        // Malikah's Well
        Room(69, 1, new(277.79f, 17f, 204.24f), [new(9849, 8252, "greater armadillo", true)]),
        Room(69, 2, new(207.93f, -86f, 274.92f), [new(9850, 8250, "amphibious Talos", true)]),
        // Amaurot
        Room(67, 1, new(-79.51f, 748.25f, 81.65f), [new(10166, 8201, "the First Beast", true)]),
        Room(67, 2, new(59.94f, 728f, -322.82f), [new(10168, 8202, "Terminus bellwether", true)]),
        // Akadaemia Anyder
        Room(71, 1, new(-305f, -30.25f, 220.5f), [new(10155, 8235, "Cladoselache", true), new(10156, 8236, "Doliodus", true)]),
        Room(71, 2, new(-224f, -27f, -25f), [new(9374, 8272, "morbol marquis", true)]),
        // the Grand Cosmos
        Room(73, 1, new(2f, 0f, 187f), [new(11290, 9041, "Seeker of Solitude", true)]),
        Room(73, 2, new(-9f, -12.5f, -69f), [new(11268, 9044, "leannan sith", true)]),
        // Anamnesis Anyder
        Room(74, 1, new(-39.99f, 95f, 295f), [new(11481, 9260, "Unknown", true)]),
        // the Heroes' Gauntlet
        Room(75, 1, new(-680f, -24f, 464f), [new(11756, 9505, "spectral thief", true)]),
        Room(75, 2, new(-405.67f, 1.33f, -526.42f), [new(11761, 9508, "spectral necromancer", true)]),
        // Matoya's Relict
        Room(76, 1, new(-180f, -220f, -131f), [new(12300, 9735, "mudman", true)]),
        Room(76, 2, new(2f, 150.25f, -140.68f), [new(12415, 9738, "nixie", true)]),
        // Paglth'an
        Room(77, 1, new(-520f, 0f, 145f), [new(12649, 10075, "amhuluk", true)]),
        Room(77, 2, new(-175f, -18f, 9f), [new(12716, 10076, "magitek core", true)]),
        // the Tower of Zot
        Room(78, 1, new(68f, -442.75f, -120.5f), [new(13294, 10256, "Minduruva", true)]),
        Room(78, 2, new(-258f, -168.75f, -21f), [new(13295, 10257, "Sanduruva", true)]),
        // the Tower of Babil
        Room(80, 1, new(-300.18f, -175f, 71.14f), [new(13303, 10279, "Barnabas", true)]),
        Room(80, 2, new(221f, 1f, 306.1f), [new(13306, 10282, "Lugae", true)]),
        // Vanaspati
        Room(83, 1, new(-375.15f, 14.5f, 93.58f), [new(13288, 10717, "Terminus snatcher", true)]),
        Room(83, 2, new(-295.14f, 41.5f, -341.11f), [new(13289, 10718, "Terminus wrecker", true)]),
        // Ktisis Hyperboreia
        Room(82, 1, new(-143.55f, 496f, 44.92f), [new(13091, 10396, "Lyssa", true)]),
        Room(82, 2, new(0.44f, 630.25f, 44.16f), [new(13349, 10398, "Ladon Lord", true)]),
        // the Aitiascope
        Room(81, 1, new(-6.01f, 164.17f, 479.33f), [new(13417, 10290, "Livia the Undeterred", true)]),
        Room(81, 2, new(11f, -211.25f, 144f), [new(13419, 10292, "Rhitahtyn the Unshakable", true)]),
        // the Dead Ends
        Room(84, 1, new(266.5f, 501.25f, -178f), [new(13508, 10313, "caustic Grebuloff", true)]),
        Room(84, 2, new(-105f, 0.25f, -210f), [new(13510, 10315, "Peacekeeper", true)]),
        // Smileton
        Room(85, 1, new(-45f, 196f, -19.97f), [new(13519, 10331, "face", true)]),
        Room(85, 2, new(64f, -38.75f, -112f), [new(13521, 10333, "frameworker", true)]),
        // the Stigma Dreamscape
        Room(79, 1, new(-144f, 684f, -122f), [new(13335, 10401, "Proto-Omega", true)]),
        Room(79, 2, new(0f, -712f, 7f), [new(13334, 10403, "Arch-Lambda", true)]),
        // Alzadaal's Legacy
        Room(87, 1, new(124f, 303.5f, -85f), [new(14457, 11241, "ambujam", true)]),
        Room(87, 2, new(-0.19f, -16f, -182f), [new(14444, 11239, "armored chariot", true)]),
        // the Fell Court of Troia
        Room(88, 1, new(170f, -700f, 103f), [new(14694, 11382, "evil dreamer", true)]),
        Room(88, 2, new(2f, -697.83f, -139f), [new(14701, 11384, "Beatrice", true)]),
        // Lapis Manalis
        Room(89, 1, new(24f, 386.25f, -734f), [new(15614, 11992, "Albion", true)]),
        Room(89, 2, new(350f, 34f, -385f), [new(14705, 10308, "Galatea Magna", true)]),
        // the Aetherfont
        Room(90, 1, new(-322.01f, 0f, 129f), [new(16107, 12336, "Lyngbakr", true)]),
        Room(90, 2, new(422.97f, 19.97f, -399.61f), [new(16106, 12337, "Arkas", true)]),
        // the Lunar Subterrane
        Room(91, 1, new(-400.95f, -550.5f, -213.09f), [new(16354, 12500, "dark elf", true)]),
        Room(91, 2, new(0.4f, 200f, 90.27f), [new(16418, 12484, "Damcyan antlion", true)]),
        // Ihuykatumu
        Room(94, 1, new(35f, -202.5f, -86f), [new(16784, 12723, "prime punutiy", true)]),
        Room(94, 2, new(80f, -133.93f, 62f), [new(16789, 12716, "Drowsie", true)]),
        // Worqor Zormor
        Room(92, 1, new(-108f, 11f, 131.81f), [new(16729, 12699, "Ryoqor Terteh", true)]),
        Room(92, 2, new(-53.05f, 323f, -48.03f), [new(16733, 12703, "Kahderyor", true)]),
        // the Skydeep Cenote
        Room(96, 1, new(-105.06f, -52f, -155.62f), [new(16851, 12755, "Feather Ray", true)]),
        Room(96, 2, new(-85f, -210f, -145f), [new(16772, 12888, "Firearms", true)]),
        // Vanguard
        Room(97, 1, new(-100f, 7f, 216.27f), [new(16669, 12750, "Vanguard commander R8", true)]),
        Room(97, 2, new(2f, 7.18f, -86.67f), [new(16951, 12757, "Protector", true)]),
        // Origenics
        Room(93, 1, new(-88f, -120f, -172.36f), [new(16773, 12741, "Herpekaris", true)]),
        Room(93, 2, new(-172f, -94f, -141.93f), [new(16752, 12693, "Deceiver", true)]),
        // Alexandria
        Room(95, 1, new(852f, 46.07f, 831f), [new(16755, 12844, "Antivirus X", true)]),
        Room(95, 2, new(-533.05f, -466f, -362f), [new(16746, 12864, "Amalgam", true)]),
        // Tender Valley
        Room(98, 1, new(-65f, -4f, 485f), [new(16948, 12889, "barreltender", true)]),
        Room(98, 2, new(-128f, -174f, -43.75f), [new(16830, 12853, "Anthracite", true)]),
        // The Strayborough Deadwalk
        Room(99, 1, new(0.01f, -29f, 140.27f), [new(16771, 13073, "His Royal Headness Leonogg I", true)]),
        Room(99, 2, new(17f, -38f, -159.5f), [new(16842, 12760, "Jack-in-the-Pot", true)]),
        // Yuweyawata Field Station
        Room(100, 1, new(73.02f, -0.75f, 288.72f), [new(17985, 13623, "Lindblum zaghnal", true)]),
        Room(100, 2, new(116f, 12.5f, -62.5f), [new(17994, 13634, "Overseer Kanilokka", true)]),
        // the Underkeep
        Room(101, 1, new(-248f, -70f, 122f), [new(18321, 13753, "gargant", true)]),
        Room(101, 2, new(-0.08f, -234f, -173.37f), [new(18349, 13757, "soldier S0", true)]),
        // the Meso Terminal
        Room(102, 1, new(270f, -582.5f, 20f), [new(18575, 13970, "chirurgeon general", true)]),
        Room(102, 2, new(58f, -490f, -237f), [new(18576, 14047, "bloody headsman", true), new(18577, 14049, "pale headsman", true), new(18578, 14048, "ravenous headsman", true), new(18579, 14050, "pestilent headsman", true)]),
        // Mistwake
        Room(103, 1, new(84f, 45.75f, 377f), [new(18497, 14270, "Treno catoblepas", true)]),
        Room(103, 2, new(280.9f, -98f, -284.99f), [new(19063, 14271, "Amdusias", true)]),
        // the Clyteum
        Room(104, 1, new(-615f, 0f, 574f), [new(19500, 14716, "eye of the scorpion", true)]),
        Room(104, 2, new(660f, -15f, -141f), [new(19519, 14734, "chort", true)]),
        // Raids added from the full list (2026-12-19): room positions are checked on the game's collision files.
        // the Labyrinth of the Ancients: the halls of the three paths (Decay, Vice, Redemption).
        Room(30001, 1, new(-451f, 25.51f, 21f), [new(2347, 706, "bone dragon", true)]),
        Room(30001, 2, new(450.8f, 66.21f, 281.7f), [new(2350, 710, "Thanatos", true)]),
        Room(30001, 3, new(-110f, 68.04f, -370f), [new(2354, 727, "king behemoth", true)]),
        // Alliance raids: planmap "LVD_boss<N>" markers moved onto the cached navmesh; N is the boss number.
        // Syrcus Tower. Round 4: planmap LVD_mboss_0<N> PopRanges, names from the objective text. Room 1 stood in
        // Xande's arena before round 4; it keeps its key (saved profiles), only the position changed.
        Room(30011, 1, new(0f, -589.76f, -156f), [new(3009, 2809, "Scylla", true)]),
        Room(30011, 2, new(2.1f, 0.23f, -179.6f), [new(3031, 2815, "Glasya Labolas", true)]),
        Room(30011, 3, new(14.2f, 600f, -178.6f), [new(3040, 2821, "Amon", true)]),
        // the World of Darkness: planmap LVD_boss_01..03.
        Room(30020, 1, new(-147f, 34f, 296f), [new(3584, 3231, "Angra Mainyu", true)]),
        Room(30020, 2, new(200f, 82.01f, 190f), [new(3580, 3227, "five-headed dragon", true)]),
        Room(30020, 3, new(0f, -500.28f, -198f), [new(3574, 3234, "Cerberus", true)]),
        // the Void Ark: LVD_boss_1..3_gimmick event ranges.
        Room(30029, 1, new(-288f, 196.5f, 0f), [new(5111, 4613, "Cetus", true)]),
        Room(30029, 2, new(0f, -192f, 130f), [new(5105, 4623, "Irminsul", true), new(5103, 4624, "sawtooth", true)]),
        Room(30029, 3, new(288f, -415.88f, 138.75f), [new(5139, 4626, "Cuchulainn", true)]),
        // the Weeping City of Mhach. Boss 3 (Ozma): the arena is a ring around a hole; the point is the boss layer's own
        // pop where the ring meets the entry bridge (30/36 probes). It has floor in all 24 directions at the spawn distance
        // (5 m), so the player and a single opponent placed in front of them in any facing stand on the floor
        // (GroundQuery.Raycast, Tests/QuestBattle/RaidBattles.cs).
        Room(30038, 1, new(16f, -0.6f, -29f), [new(5687, 4871, "Arachne Eve", true)]),
        Room(30038, 2, new(-300f, -74.11f, -390f), [new(5671, 4878, "Forgall", true)]),
        Room(30038, 3, new(280.39f, -445f, -387.89f), [new(5472, 4896, "Ozma", true)]),
        // Dun Scaith: LVD_BOSS_01/02 pops, the Queen's Graces and the Queen's Pride (the last two are deduced from the
        // objective order and the BG boss layers).
        Room(30047, 1, new(326f, 2.87f, 409.5f), [new(6415, 5507, "Deathgaze Hollow", true)]),
        Room(30047, 2, new(-350f, -7f, 240f), [new(6440, 5509, "Ferdiad Hollow", true)]),
        Room(30047, 3, new(0f, -600f, -50f), [new(6503, 3780, "Proto Ultima", true)]),
        Room(30047, 4, new(-350f, 1f, -50f), [new(6479, 5515, "Scathach", true)]),
        // the Royal City of Rabanastre
        Room(30058, 1, new(-310f, 1.5f, 265f), [new(8091, 6929, "Mateus, the Corrupt", true)]),
        Room(30058, 2, new(-320f, 10.46f, -20f), [new(8067, 6922, "Hashmal, Bringer of Order", true)]),
        Room(30058, 3, new(106f, -694f, -169f), [new(8111, 6941, "Rofocale", true)]),
        // the Ridorana Lighthouse
        Room(30068, 1, new(-199.94f, 5f, 98.59f), [new(8794, 7245, "Famfrit, the Darkening Cloud", true)]),
        // the Orbonne Monastery
        Room(30077, 1, new(601.93f, 0f, 321.83f), [new(9655, 7919, "Mustadio", true)]),
        Room(30077, 2, new(600f, -31f, -40.27f), [new(9759, 7931, "Agrias", true)]),
        Room(30077, 3, new(-598f, -586f, -574f), [new(9687, 7899, "the Thunder God", true)]),
        // the Copied Factory
        Room(30087, 1, new(-490f, 401f, 20.51f), [new(11361, 9141, "serial-jointed command model", true)]),
        Room(30087, 2, new(-831f, 0.25f, -225f), [new(11307, 9143, "Hobbes", true)]),
        // Round 4: planmap LVD_2P_BOSS_03 PC PopRange (the LVD_BOSS_03 pop is in the air); named by hand.
        Room(30087, 3, new(900f, -686f, 630.4f), [new(9559, 9147, "Engels", true)]),
        // the Puppets' Bunker
        Room(30096, 1, new(-230f, 30f, 209.51f), [new(11938, 9642, "813P-operated aegis unit", true)]),
        Room(30096, 2, new(-228.12f, -150.38f, -171.81f), [new(11792, 9364, "724P-operated superior flight unit (A-lpha)", true)]),
        Room(30096, 3, new(204f, -500f, -76.43f), [new(11972, 9646, "the Compound", true)]),
        // the Tower at Paradigm's Breach
        Room(30105, 1, new(-799.97f, -800f, -705.51f), [new(12728, 9955, "Knave of Hearts", true)]),
        // Aglaia
        Room(30115, 1, new(8f, 20f, 716.85f), [new(14603, 11281, "Byregot", true)]),
        // Round 4: planmap LVD_boss_02 MapRange (the arena platform); named by hand.
        Room(30115, 2, new(-18.1f, 475.11f, 267.5f), [new(14550, 11302, "Rhalgr", true)]),
        Room(30115, 3, new(-750f, -932f, -750f), [new(14545, 11277, "Azeyma", true)]),
        // Euphrosyne
        Room(30125, 1, new(-2f, 90f, -236f), [new(15745, 12065, "Nophica", true)]),
        Room(30125, 2, new(50f, 210f, -734.49f), [new(15583, 12062, "Althyk", true), new(15584, 12061, "Nymeia", true)]),
        // Thaleia. Round 4: planmap LVD_Boss1_Base MapRange, Boss2_Common PopRange, Boss3_base_down PopRange; named by hand.
        Room(30134, 1, new(-945f, -842f, 945f), [new(16460, 11298, "Thaliak", true)]),
        Room(30134, 2, new(-4f, -163.5f, -885f), [new(16420, 11299, "Llymlaen", true)]),
        Room(30134, 3, new(-2f, 50f, 765f), [new(16493, 11300, "Oschon", true)]),
        // San d'Oria: The Second Walk (Boss<N>_base layers).
        Room(30153, 1, new(-850f, -900f, 790f), [new(18748, 14053, "Faithbound Kirin", true)]),
        Room(30153, 2, new(800f, 380f, 800f), [new(18712, 14230, "Omega, the One", true), new(18713, 14231, "Ultima, the Feared", true)]),
        Room(30153, 3, new(-200f, -900f, 150f), [new(18680, 14043, "Kam'lanaut", true)]),
        // Windurst: The Third Walk
        Room(30163, 1, new(0f, 30f, -720f), [new(19871, 14778, "Shantotto the Demon", true)]),
        Room(30163, 2, new(0f, -450f, 390.2f), [new(19804, 14529, "Alexander Resurrected", true)]),
        Room(30163, 3, new(-820f, -900f, -820f), [new(19950, 14779, "Promathia", true)]),
        // Variant dungeon rooms (titles final, see VariantRoom).
        .. VariantRooms(),
    ];

    private static readonly Dictionary<uint, DutyBattle> ByKey = All.Concat(Intermediate).ToDictionary(d => d.Key);
    internal static DutyBattle? Find(uint key) => ByKey.GetValueOrDefault(key);
    private static readonly HashSet<uint> WithRooms = Intermediate.Select(d => d.Instance).ToHashSet();
    internal static bool HasRooms(uint instance) => WithRooms.Contains(instance);
}
