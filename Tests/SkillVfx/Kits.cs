using CombatSimulator.Npcs;

/// <summary>
/// One attack as the plugin's kit providers build it from the installed game (level 100, 4 skills a job, 3 a monster;
/// read 2026-12-19). Lengths of effect files are in seconds, as authored (99 = it loops).
/// </summary>
/// <param name="Cast">The cast time an enemy really takes: only area skills have one.</param>
/// <param name="StrikeFrame">The authored strike (30 fps), 0 = none.</param>
/// <param name="Motion">The animation's length as AnimationController.ResolveActionAnimationDuration reads it.</param>
/// <param name="InMotion">The effects inside its motion: (delay, time to removal, authored length).</param>
/// <param name="CasterFiles">What the strike adds at the caster, and <paramref name="TargetFiles"/> on the struck: files the motion does not have.</param>
internal sealed record Skill(uint Id, string Name, NpcAttackStyle Style, float Cooldown, float Cast, int Mp, int StrikeFrame,
    float Motion, bool Area, float[] CastFiles, (float Delay, float Ttl, float Length)[] InMotion, float[] CasterFiles, float[] TargetFiles);

internal static class Kits
{
    internal static readonly Skill[][] Jobs =
    [
        // PLD
        [
            new(16460, "Atonement", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.27f, false, [], [(0.0f, 3.23f, 3.5f), (0.0f, 3.23f, 4.23f), (0.33f, 2.9f, 3.03f), (1.17f, 2.5f, 3.1f)], [], []),
            new(3539, "Royal Authority", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 2.0f, false, [], [(0.0f, 3.67f, 3.5f), (0.4f, 3.27f, 10.13f), (0.67f, 3.0f, 6.87f), (0.9f, 2.77f, 1.87f), (1.2f, 2.5f, 2.1f), (1.33f, 2.5f, 3.0f), (1.33f, 2.5f, 5.5f), (1.4f, 2.5f, 1.87f)], [], []),
            new(3538, "Goring Blade", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 11, 1.33f, false, [], [(0.0f, 3.3f, 3.5f), (0.37f, 2.93f, 2.07f), (0.43f, 2.87f, 3.3f), (0.5f, 2.8f, 3.0f), (0.7f, 2.6f, 1.87f), (0.73f, 2.57f, 4.5f), (0.9f, 2.5f, 1.53f)], [], []),
            new(16457, "Prominence", NpcAttackStyle.Melee, 2.5f, 0.0f, 2168, 15, 0.5f, true, [], [(0.0f, 3.33f, 3.5f), (0.0f, 3.33f, 3.5f), (0.4f, 2.93f, 3.0f)], [], [0.57f]),
        ],
        // WAR
        [
            new(3549, "Fell Cleave", NpcAttackStyle.Melee, 2.5f, 0.0f, 2010, 15, 1.5f, false, [], [(0.0f, 4.0f, 3.5f), (0.1f, 3.9f, 6.57f), (0.23f, 3.77f, 3.83f), (0.87f, 3.13f, 1.87f), (1.03f, 2.97f, 3.0f)], [], []),
            new(49, "Inner Beast", NpcAttackStyle.Melee, 2.5f, 0.0f, 2010, 24, 1.0f, false, [], [(0.0f, 3.0f, 3.5f), (0.7f, 2.5f, 2.17f), (0.77f, 2.5f, 1.43f), (0.8f, 2.5f, 1.4f), (1.0f, 2.5f, 2.13f)], [], []),
            new(45, "Storm's Eye", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.83f, false, [], [(0.0f, 3.67f, 3.5f), (0.0f, 3.67f, 2.8f), (0.0f, 3.67f, 4.67f), (0.0f, 3.67f, 4.5f), (1.3f, 2.5f, 3.83f)], [], []),
            new(3550, "Decimate", NpcAttackStyle.Melee, 2.5f, 0.0f, 2190, 0, 2.0f, true, [], [(0.0f, 4.0f, 3.5f), (0.0f, 4.0f, 4.73f), (0.3f, 3.7f, 2.07f), (1.17f, 2.83f, 2.17f), (1.43f, 2.57f, 6.33f)], [], [2.13f]),
        ],
        // DRG
        [
            new(36954, "Lance Barrage", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.5f, false, [], [(0.0f, 2.9f, 3.5f), (0.0f, 2.9f, 3.77f), (0.37f, 2.53f, 4.37f)], [], []),
            new(36955, "Spiral Blow", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.53f, false, [], [(0.0f, 2.67f, 3.5f), (0.0f, 2.67f, 3.87f), (0.0f, 2.67f, 5.23f), (0.33f, 2.5f, 1.73f), (0.33f, 2.5f, 4.0f)], [], []),
            new(25771, "Heavens' Thrust", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.8f, false, [], [(0.0f, 3.37f, 3.5f), (0.0f, 3.37f, 5.0f), (0.0f, 3.37f, 3.93f), (0.97f, 2.5f, 3.0f)], [], []),
            new(25772, "Chaotic Spring", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 9, 2.2f, false, [], [(0.0f, 3.6f, 3.5f), (0.27f, 3.33f, 5.9f), (0.3f, 3.3f, 4.67f)], [], []),
        ],
        // BRD
        [
            new(16495, "Burst Shot", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.33f, false, [], [(0.0f, 3.33f, 3.5f), (0.0f, 3.33f, 2.7f), (0.0f, 3.33f, 2.67f)], [], []),
            new(7409, "Refulgent Arrow", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 40, 1.33f, false, [], [(0.0f, 4.0f, 3.5f), (0.0f, 4.0f, 4.53f), (0.0f, 4.0f, 4.53f), (0.0f, 4.0f, 4.7f)], [], []),
            new(7406, "Caustic Bite", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.17f, false, [], [(0.0f, 3.17f, 3.5f), (0.0f, 3.17f, 4.3f)], [], [2.13f]),
            new(36977, "Radiant Encore", NpcAttackStyle.Melee, 2.5f, 0.0f, 3068, 0, 2.03f, true, [], [(0.0f, 4.17f, 3.5f), (0.0f, 4.17f, 2.13f), (0.0f, 4.17f, 9.07f), (0.0f, 4.17f, 7.77f), (0.0f, 4.17f, 7.6f)], [], []),
        ],
        // WHM
        [
            new(25859, "Glare III", NpcAttackStyle.Magic, 2.5f, 0.0f, 5096, 35, 1.17f, false, [4.7f, 5.87f], [(0.37f, 2.5f, 1.07f), (0.37f, 2.5f, 3.9f)], [], [2.13f]),
            new(16533, "Glare", NpcAttackStyle.Magic, 2.5f, 0.0f, 5096, 35, 1.17f, false, [4.7f, 5.87f], [(0.37f, 2.5f, 1.7f), (0.37f, 2.5f, 6.13f)], [], [2.13f]),
            new(7431, "Stone IV", NpcAttackStyle.Magic, 2.5f, 0.0f, 5096, 0, 0.87f, false, [4.8f, 5.87f], [(0.43f, 2.5f, 4.83f)], [], []),
            new(37009, "Glare IV", NpcAttackStyle.Magic, 2.5f, 0.0f, 2548, 0, 1.7f, true, [4.7f, 5.87f], [(0.1f, 3.63f, 6.0f), (0.27f, 3.47f, 4.43f)], [], []),
        ],
        // BLM
        [
            new(152, "Fire III", NpcAttackStyle.Magic, 2.5f, 0.0f, 8500, 0, 1.13f, false, [4.73f, 4.53f], [(0.47f, 2.67f, 4.53f), (0.47f, 2.67f, 2.77f), (1.0f, 2.5f, 1.0f)], [], []),
            new(154, "Blizzard III", NpcAttackStyle.Magic, 2.5f, 0.0f, 8500, 0, 0.9f, false, [4.73f, 4.53f], [(0.03f, 2.87f, 3.17f), (0.03f, 2.87f, 1.53f), (0.43f, 2.5f, 2.13f), (0.47f, 2.5f, 40.1f), (0.6f, 2.5f, 1.0f), (0.9f, 2.5f, 5.53f)], [], []),
            new(16505, "Despair", NpcAttackStyle.Magic, 2.5f, 0.0f, 6884, 0, 0.67f, false, [4.73f, 6.03f], [(0.0f, 2.5f, 3.0f), (0.33f, 2.5f, 1.0f)], [], []),
            new(36989, "Flare Star", NpcAttackStyle.Magic, 2.5f, 2.0f, 7060, 15, 0.6f, true, [4.73f], [(0.0f, 2.5f, 6.33f), (0.73f, 2.5f, 5.0f)], [], []),
        ],
        // NIN
        [
            new(3563, "Armor Crush", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.27f, false, [], [(0.0f, 3.33f, 3.5f), (0.47f, 2.87f, 2.0f), (0.93f, 2.5f, 3.17f)], [], []),
            new(2255, "Aeolian Edge", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.5f, false, [], [(0.03f, 3.3f, 3.5f), (0.13f, 3.2f, 2.1f), (0.4f, 2.93f, 3.47f), (0.9f, 2.5f, 3.33f)], [], []),
            new(2242, "Gust Slash", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 1.73f, false, [], [(0.0f, 3.03f, 3.5f), (0.17f, 2.87f, 2.0f), (0.27f, 2.77f, 1.8f), (0.77f, 2.5f, 3.37f), (1.0f, 2.5f, 1.93f)], [], []),
            new(16488, "Hakke Mujinsatsu", NpcAttackStyle.Melee, 2.5f, 0.0f, 2168, 14, 0.47f, true, [], [(0.0f, 2.5f, 3.5f), (0.0f, 2.5f, 4.47f)], [], [2.47f]),
        ],
        // SAM
        [
            new(36963, "Gyofu", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 0, 0.8f, false, [], [(0.0f, 2.5f, 3.5f), (0.4f, 2.5f, 2.97f), (0.4f, 2.5f, 3.63f)], [], []),
            new(7480, "Yukikaze", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 21, 1.33f, false, [], [(0.0f, 3.33f, 3.5f), (0.37f, 2.97f, 4.33f), (0.7f, 2.63f, 3.73f), (1.33f, 2.5f, 3.23f)], [], []),
            new(7482, "Kasha", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 14, 1.7f, false, [], [(0.0f, 4.33f, 3.5f), (0.03f, 4.3f, 5.63f), (0.47f, 3.87f, 4.17f)], [], []),
            new(25780, "Fuko", NpcAttackStyle.Melee, 2.5f, 0.0f, 2168, 19, 0.57f, true, [], [(0.0f, 2.87f, 3.5f), (0.0f, 2.87f, 2.67f)], [], [2.13f]),
        ],
        // RDM
        [
            new(25855, "Verthunder III", NpcAttackStyle.Magic, 2.5f, 0.0f, 8500, 0, 1.5f, false, [4.8f, 6.03f], [(0.0f, 2.97f, 4.0f), (0.0f, 2.97f, 5.6f)], [], []),
            new(25856, "Veraero III", NpcAttackStyle.Magic, 2.5f, 0.0f, 8500, 0, 0.63f, false, [4.93f, 5.87f], [(0.4f, 2.57f, 1.37f), (0.4f, 2.57f, 4.0f), (0.4f, 2.57f, 6.33f)], [], []),
            new(7507, "Veraero", NpcAttackStyle.Magic, 2.5f, 0.0f, 8500, 19, 1.5f, false, [4.93f, 5.87f], [(0.4f, 2.57f, 3.2f)], [], [2.13f]),
            new(16526, "Impact", NpcAttackStyle.Magic, 2.5f, 5.0f, 8500, 17, 1.33f, true, [4.7f, 99.0f], [(0.57f, 2.5f, 4.07f)], [], []),
        ],
        // RPR
        [
            new(24382, "Gibbet", NpcAttackStyle.Melee, 2.5f, 0.0f, 2888, 11, 2.63f, false, [], [(0.0f, 4.43f, 3.5f), (0.0f, 4.43f, 99.0f), (0.2f, 4.23f, 5.27f), (0.37f, 4.07f, 4.43f), (0.63f, 3.8f, 3.0f), (1.67f, 2.77f, 0.27f)], [], []),
            new(24383, "Gallows", NpcAttackStyle.Melee, 2.5f, 0.0f, 2888, 10, 2.4f, false, [], [(0.0f, 4.37f, 3.5f), (0.0f, 4.37f, 99.0f), (0.27f, 4.1f, 4.6f), (0.33f, 4.03f, 4.23f), (1.5f, 2.87f, 4.17f), (1.6f, 2.77f, 0.5f)], [], []),
            new(24375, "Infernal Slice", NpcAttackStyle.Melee, 2.5f, 0.0f, 1988, 12, 2.33f, false, [], [(0.0f, 4.17f, 3.5f), (0.17f, 4.0f, 5.6f), (0.4f, 3.77f, 4.4f), (1.8f, 2.5f, 0.27f)], [], []),
            new(24377, "Nightmare Scythe", NpcAttackStyle.Melee, 2.5f, 0.0f, 2168, 20, 1.33f, true, [], [(0.0f, 3.3f, 3.5f), (0.0f, 3.3f, 4.73f), (0.03f, 3.27f, 2.27f), (0.6f, 2.7f, 0.53f)], [], [2.13f]),
        ],
    ];

    /// <summary>Each family's skills, and the moves its auto-attacks borrow.</summary>
    internal static readonly (Skill[] Kit, Skill[] Autos)[] Monsters =
    [
        // d0001
        ([
            new(825, "Choco Medica", NpcAttackStyle.Melee, 11.5f, 1.5f, 5164, 20, 0.07f, true, [4.17f, 4.53f], [(0.0f, 3.0f, 3.0f), (0.07f, 2.93f, 3.67f)], [], [2.13f]),
            new(817, "Choco Strike", NpcAttackStyle.Melee, 10.0f, 0.0f, 1920, 25, 0.67f, true, [], [(0.0f, 3.13f, 3.0f), (0.67f, 2.5f, 4.63f)], [], [3.4f]),
            new(820, "Choco Drop", NpcAttackStyle.Melee, 10.0f, 0.0f, 1812, 20, 0.67f, false, [], [(0.0f, 3.3f, 3.0f), (0.47f, 2.83f, 3.33f), (0.67f, 2.63f, 3.4f)], [], []),
        ],
        [
            new(817, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 25, 0.67f, true, [], [(0.0f, 3.13f, 3.0f), (0.67f, 2.5f, 4.63f)], [], [3.4f]),
            new(819, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 19, 0.67f, false, [], [(0.0f, 3.33f, 3.0f), (0.17f, 3.17f, 3.67f), (0.63f, 2.7f, 2.5f)], [], []),
            new(820, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.67f, false, [], [(0.0f, 3.3f, 3.0f), (0.47f, 2.83f, 3.33f), (0.67f, 2.63f, 3.4f)], [], []),
            new(821, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 22, 0.73f, true, [], [(0.0f, 3.27f, 3.0f), (0.27f, 3.0f, 3.0f)], [], [2.37f]),
            new(822, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 19, 0.63f, false, [], [(0.0f, 3.0f, 3.0f), (0.63f, 2.5f, 3.23f)], [], []),
            new(823, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.67f, false, [], [(0.0f, 3.03f, 3.0f), (0.6f, 2.5f, 1.33f), (0.67f, 2.5f, 3.07f)], [], []),
        ]),
        // m0040
        ([
            new(505, "Petribreath", NpcAttackStyle.Melee, 33.0f, 3.0f, 8500, 26, 0.47f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.47f, 2.87f, 3.87f)], [], [2.13f]),
            new(506, "Numbing Breath", NpcAttackStyle.Melee, 33.0f, 3.0f, 8500, 26, 0.47f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.47f, 2.87f, 3.4f)], [], [2.13f]),
            new(504, "Hammer Beak", NpcAttackStyle.Melee, 10.0f, 0.0f, 2708, 20, 0.67f, false, [], [(0.0f, 3.57f, 3.0f), (0.67f, 2.9f, 3.0f)], [], []),
        ],
        [
            new(504, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.67f, false, [], [(0.0f, 3.57f, 3.0f), (0.67f, 2.9f, 3.0f)], [], []),
            new(505, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 26, 0.47f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.47f, 2.87f, 3.87f)], [], [2.13f]),
            new(506, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 26, 0.47f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.47f, 2.87f, 3.4f)], [], [2.13f]),
            new(507, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 26, 0.47f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.47f, 2.87f, 3.4f)], [], [2.13f]),
            new(508, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 26, 0.47f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.47f, 2.87f, 3.4f)], [], [2.13f]),
        ]),
        // m0076
        ([
            new(537, "Magitek Ray", NpcAttackStyle.Melee, 13.0f, 3.0f, 8500, 23, 0.77f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.6f, 2.73f, 3.0f), (0.77f, 2.57f, 1.67f), (0.8f, 2.53f, 4.0f)], [], [2.97f]),
            new(32418, "Exhaust", NpcAttackStyle.Melee, 18.0f, 3.0f, 8500, 34, 0.93f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.93f, 2.5f, 2.5f)], [], [2.13f]),
            new(534, "Grand Sword", NpcAttackStyle.Melee, 12.5f, 2.5f, 7696, 30, 0.9f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.9f, 2.5f, 2.0f)], [], [1.4f]),
        ],
        [
            new(534, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 30, 0.9f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.9f, 2.5f, 2.0f)], [], [1.4f]),
            new(537, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 23, 0.77f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.6f, 2.73f, 3.0f), (0.77f, 2.57f, 1.67f), (0.8f, 2.53f, 4.0f)], [], [2.97f]),
            new(539, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 34, 0.93f, true, [5.5f], [(0.0f, 3.33f, 3.0f), (0.93f, 2.5f, 2.5f)], [], [3.0f]),
        ]),
        // m0181
        ([
            new(1654, "Acid Mist", NpcAttackStyle.Melee, 32.5f, 2.5f, 8368, 34, 0.8f, true, [5.5f], [(0.0f, 3.13f, 3.0f), (0.8f, 2.5f, 3.73f)], [], [3.77f]),
            new(10373, "Digestive Fluid", NpcAttackStyle.Melee, 14.0f, 0.0f, 8500, 24, 0.8f, false, [5.5f], [(0.0f, 3.13f, 3.0f), (0.53f, 2.6f, 4.03f), (0.8f, 2.5f, 3.7f)], [], []),
        ],
        [
            new(1653, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 24, 0.8f, false, [], [(0.0f, 3.13f, 3.0f), (0.53f, 2.6f, 4.03f), (0.8f, 2.5f, 3.7f)], [], []),
            new(1654, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 34, 0.8f, true, [5.5f], [(0.0f, 3.13f, 3.0f), (0.8f, 2.5f, 3.73f)], [], [3.77f]),
        ]),
        // m0299
        ([
            new(1291848833, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 16, 0.6f, false, [], [(0.4f, 2.5f, 4.67f), (0.6f, 2.5f, 1.1f)], [], []),
            new(1291848834, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 16, 0.6f, false, [], [(0.0f, 2.5f, 3.0f), (0.0f, 2.5f, 3.7f), (0.6f, 2.5f, 2.6f), (0.6f, 2.5f, 1.1f)], [], []),
            new(1291848838, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 21, 0.97f, false, [], [(0.4f, 2.6f, 5.1f), (0.7f, 2.5f, 1.53f), (0.97f, 2.5f, 4.0f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 16, 0.6f, false, [], [(0.4f, 2.5f, 4.67f), (0.6f, 2.5f, 1.1f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 16, 0.6f, false, [], [(0.0f, 2.5f, 3.0f), (0.0f, 2.5f, 3.7f), (0.6f, 2.5f, 2.6f), (0.6f, 2.5f, 1.1f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 36, 0.07f, false, [], [(0.0f, 7.0f, 3.0f), (0.07f, 6.93f, 11.2f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 21, 0.97f, false, [], [(0.0f, 3.0f, 5.2f), (0.97f, 2.5f, 4.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 21, 0.97f, false, [], [(0.0f, 3.0f, 5.2f), (0.97f, 2.5f, 4.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 21, 0.97f, false, [], [(0.4f, 2.6f, 5.1f), (0.7f, 2.5f, 1.53f), (0.97f, 2.5f, 4.0f)], [], []),
        ]),
        // m0403
        ([
            new(34250, "Shadow Kasumi-giri", NpcAttackStyle.Melee, 11.0f, 1.0f, 3334, 11, 0.1f, true, [5.5f], [(0.0f, 2.87f, 3.67f), (0.03f, 2.83f, 2.0f)], [], []),
            new(34224, "Triple Kasumi-giri", NpcAttackStyle.Melee, 16.0f, 5.0f, 8500, 11, 0.1f, true, [], [(0.0f, 2.87f, 2.0f), (0.0f, 2.87f, 3.0f)], [], []),
            new(34221, "Kenki Release", NpcAttackStyle.Melee, 15.0f, 5.0f, 8500, 0, 0.7f, true, [5.5f], [(0.7f, 2.63f, 8.0f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 19, 0.63f, false, [], [(0.0f, 3.33f, 3.0f), (0.63f, 2.7f, 5.33f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 11, 0.1f, false, [], [(0.0f, 2.87f, 2.0f), (0.0f, 2.87f, 3.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 11, 0.37f, false, [], [(0.0f, 2.87f, 3.0f), (0.0f, 2.87f, 2.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 11, 0.37f, false, [], [(0.0f, 2.87f, 2.0f), (0.0f, 2.87f, 3.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 11, 0.37f, false, [], [(0.0f, 2.87f, 2.0f), (0.0f, 2.87f, 3.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 11, 0.1f, false, [], [(0.0f, 2.87f, 3.0f), (0.0f, 2.87f, 2.0f)], [], []),
        ]),
        // m0416
        ([
            new(1291848834, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 34, 1.17f, false, [], [(0.0f, 3.0f, 3.0f), (0.53f, 2.5f, 2.2f), (1.13f, 2.5f, 5.0f)], [], []),
            new(1291848835, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 25, 0.83f, false, [], [(0.0f, 3.83f, 3.0f), (0.83f, 3.0f, 3.0f)], [], []),
            new(1291848836, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 20, 0.67f, false, [], [(0.0f, 3.47f, 3.0f), (0.67f, 2.8f, 3.03f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 34, 1.17f, false, [], [(0.0f, 3.0f, 3.0f), (0.53f, 2.5f, 2.2f), (1.13f, 2.5f, 5.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 25, 0.83f, false, [], [(0.0f, 3.83f, 3.0f), (0.83f, 3.0f, 3.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.67f, false, [], [(0.0f, 3.47f, 3.0f), (0.67f, 2.8f, 3.03f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.67f, false, [], [(0.0f, 3.67f, 3.0f), (0.67f, 3.0f, 4.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.67f, false, [], [(0.67f, 3.0f, 3.17f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 10, 0.6f, false, [], [(0.0f, 2.5f, 3.0f), (0.0f, 2.5f, 0.0f)], [], []),
        ]),
        // m0546
        ([
            new(1291848844, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 15, 1.0f, false, [], [(0.0f, 2.5f, 3.0f), (0.47f, 2.5f, 2.4f), (0.5f, 2.5f, 3.57f)], [], []),
            new(1291848835, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 24, 0.73f, false, [], [(0.0f, 4.33f, 3.0f), (0.73f, 3.6f, 4.33f)], [], []),
            new(1291848836, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 20, 0.6f, false, [], [(0.0f, 3.67f, 3.0f), (0.6f, 3.07f, 4.07f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 28, 0.93f, false, [], [(0.27f, 2.5f, 3.1f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 24, 0.8f, false, [], [(0.8f, 2.53f, 2.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 24, 0.73f, false, [], [(0.0f, 4.33f, 3.0f), (0.73f, 3.6f, 4.33f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 20, 0.6f, false, [], [(0.0f, 3.67f, 3.0f), (0.6f, 3.07f, 4.07f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 17, 1.8f, false, [], [(0.0f, 5.0f, 3.0f), (0.5f, 4.5f, 3.67f), (1.8f, 3.2f, 3.67f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 17, 0.5f, false, [], [(0.0f, 3.67f, 3.0f), (0.5f, 3.17f, 3.67f)], [], []),
        ]),
        // m0586
        ([
            new(1291848834, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 21, 0.7f, false, [], [(0.0f, 2.9f, 3.0f), (0.5f, 2.5f, 3.0f), (0.63f, 2.5f, 3.1f), (0.7f, 2.5f, 4.33f)], [], []),
            new(1291848833, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 25, 0.83f, false, [], [(0.0f, 3.33f, 3.0f), (0.83f, 2.5f, 3.13f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 25, 0.83f, false, [], [(0.0f, 3.33f, 3.0f), (0.83f, 2.5f, 3.13f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 21, 0.7f, false, [], [(0.0f, 2.9f, 3.0f), (0.5f, 2.5f, 3.0f), (0.63f, 2.5f, 3.1f), (0.7f, 2.5f, 4.33f)], [], []),
        ]),
        // d1054
        ([
            new(1291848836, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 14, 0.47f, false, [], [(0.0f, 2.5f, 3.0f), (0.27f, 2.5f, 2.8f), (0.47f, 2.5f, 3.33f)], [], []),
            new(1291848842, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 19, 0.63f, false, [], [(0.0f, 2.5f, 3.0f), (0.0f, 2.5f, 4.67f), (0.0f, 2.5f, 3.33f), (0.37f, 2.5f, 2.27f), (0.63f, 2.5f, 2.33f)], [], []),
            new(1291848852, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 15, 0.5f, false, [], [(0.33f, 2.7f, 1.5f), (0.5f, 2.53f, 3.0f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 0, 0.23f, false, [], [(0.0f, 2.5f, 2.53f), (0.0f, 2.5f, 3.97f), (0.0f, 2.5f, 2.97f), (0.0f, 2.5f, 3.0f), (0.03f, 2.5f, 4.67f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 16, 0.53f, false, [], [(0.0f, 2.67f, 3.0f), (0.0f, 2.67f, 7.67f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 0, 0.4f, false, [], [(0.0f, 2.67f, 3.0f), (0.3f, 2.5f, 6.7f), (0.33f, 2.5f, 3.8f), (0.37f, 2.5f, 1.5f), (0.4f, 2.5f, 6.33f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 14, 0.47f, false, [], [(0.0f, 2.5f, 3.0f), (0.27f, 2.5f, 2.8f), (0.47f, 2.5f, 3.33f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 19, 3.13f, false, [], [(0.0f, 6.2f, 3.33f), (0.2f, 6.0f, 1.17f), (0.2f, 6.0f, 8.03f), (0.2f, 6.0f, 4.23f), (0.2f, 6.0f, 2.97f), (0.73f, 5.47f, 0.33f), (0.97f, 5.23f, 0.33f), (1.07f, 5.13f, 0.7f), (1.37f, 4.83f, 0.33f), (1.4f, 4.8f, 0.7f), (1.67f, 4.53f, 0.33f), (1.77f, 4.43f, 0.7f), (1.77f, 4.43f, 3.1f), (2.13f, 4.07f, 0.33f), (2.2f, 4.0f, 0.7f), (3.0f, 3.2f, 1.0f), (3.07f, 3.13f, 1.4f), (3.13f, 3.07f, 3.2f), (4.2f, 2.5f, 3.47f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 12, 0.2f, false, [], [(0.0f, 2.67f, 3.0f), (0.2f, 2.5f, 8.03f)], [], []),
        ]),
        // m0876
        ([
            new(1291848833, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 33, 1.1f, false, [], [(0.0f, 4.5f, 3.0f), (1.1f, 3.4f, 4.73f)], [], []),
            new(1291848835, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 22, 0.73f, false, [], [(0.0f, 3.27f, 3.0f), (0.73f, 2.53f, 6.1f)], [], []),
            new(1291848836, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 30, 0.9f, false, [], [(0.0f, 3.33f, 3.0f), (0.0f, 3.33f, 7.4f), (0.07f, 3.27f, 3.6f), (0.9f, 2.5f, 3.1f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 33, 1.1f, false, [], [(0.0f, 4.5f, 3.0f), (1.1f, 3.4f, 4.73f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 40, 0.6f, false, [], [(0.0f, 3.33f, 3.0f), (0.6f, 2.73f, 3.03f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 22, 0.73f, false, [], [(0.0f, 3.27f, 3.0f), (0.73f, 2.53f, 6.1f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 30, 0.9f, false, [], [(0.0f, 3.33f, 3.0f), (0.0f, 3.33f, 7.4f), (0.07f, 3.27f, 3.6f), (0.9f, 2.5f, 3.1f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 22, 0.6f, false, [], [], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 22, 0.67f, false, [], [(0.0f, 3.27f, 3.0f), (0.67f, 2.6f, 2.67f), (0.67f, 2.6f, 4.33f)], [], []),
        ]),
        // m1020
        ([
            new(1291848835, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 35, 1.17f, false, [], [(1.0f, 3.0f, 3.07f), (1.17f, 2.83f, 3.0f)], [], []),
            new(1291848833, "Special attack", NpcAttackStyle.Melee, 10.0f, 0.0f, 1988, 35, 1.07f, false, [], [(0.0f, 4.0f, 4.0f), (1.07f, 2.93f, 5.47f)], [], []),
        ],
        [
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 35, 1.07f, false, [], [(0.0f, 4.0f, 4.0f), (1.07f, 2.93f, 5.47f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 35, 0.6f, false, [], [(0.0f, 4.0f, 4.0f)], [], []),
            new(7, "auto", NpcAttackStyle.Auto, 0.0f, 0.0f, 0, 35, 1.17f, false, [], [(1.0f, 3.0f, 3.07f), (1.17f, 2.83f, 3.0f)], [], []),
        ]),
    ];

    internal const float Spark = 2.13f;
}
