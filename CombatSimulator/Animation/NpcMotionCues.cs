using System;

namespace CombatSimulator.Animation;

// Offline PAP hand/head speed peaks within four frames of authored effects.
// Only ambiguous timelines. Require the exact TMB so changed cues fall back safely.
internal static class NpcMotionCues
{
    internal static int[] Resolve(string path, ReadOnlySpan<byte> data)
    {
        uint hash = 2166136261;
        foreach (byte value in data)
            hash = unchecked((hash ^ value) * 16777619);
        return Lookup(path, hash);
    }

    internal static int[] Lookup(string path, uint hash) =>
        path switch
        {
            "chara/action/mon_sp/m0057/mon_sp006.tmb" when hash == 0xC3EB09C7 => [16, 30, 70],
            "chara/action/mon_sp/m0063/mon_sp005.tmb" when hash == 0x267C3167 => [49],
            "chara/action/mon_sp/m0103/mon_sp003.tmb" when hash == 0xF4229430 => [30],
            "chara/action/mon_sp/m0110/mon_sp016.tmb" when hash == 0x2D2CA6A2 => [50],
            "chara/action/mon_sp/m0110/mon_sp017.tmb" when hash == 0xF717D0B8 => [50],
            "chara/action/mon_sp/m0128/mon_sp010.tmb" when hash == 0x42F9EE95 => [20],
            "chara/action/mon_sp/m0130/mon_sp009.tmb" when hash == 0xB3DD1D73 => [25],
            "chara/action/mon_sp/m0139/mon_sp001.tmb" when hash == 0x74E6311E => [46],
            "chara/action/mon_sp/m0149/mon_sp001.tmb" when hash == 0xD02DD084 => [28],
            "chara/action/mon_sp/m9993/mon_sp001.tmb" when hash == 0xC3968BD5 => [43, 57],
            "chara/action/mon_sp/m0243/mon_sp001.tmb" when hash == 0x933DD0E8 => [58],
            "chara/action/mon_sp/m0244/mon_sp018.tmb" when hash == 0xBC0E8033 => [30, 56],
            "chara/action/mon_sp/m0244/mon_sp023.tmb" when hash == 0xFBE5499D => [49],
            "chara/action/mon_sp/m0244/mon_sp032.tmb" when hash == 0x71AAA2DA => [11],
            "chara/action/mon_sp/m0245/mon_sp005.tmb" when hash == 0x3DC07B81 => [50],
            "chara/action/mon_sp/m0245/mon_sp006.tmb" when hash == 0x78F428D9 => [50],
            "chara/action/mon_sp/m0245/mon_sp011.tmb" when hash == 0x062A82A9 => [50],
            "chara/action/mon_sp/m0245/mon_sp013.tmb" when hash == 0x3176A1F3 => [50],
            "chara/action/mon_sp/m0286/mon_sp014.tmb" when hash == 0x5BFE54D3 => [19],
            "chara/action/mon_sp/m0286/mon_sp015.tmb" when hash == 0x35423C9F => [19],
            "chara/action/mon_sp/m0295/mon_sp016.tmb" when hash == 0x0C405460 => [45],
            "chara/action/mon_sp/m0333/mon_sp005.tmb" when hash == 0xDF6F8DE6 => [18],
            "chara/action/mon_sp/m0336/mon_sp006.tmb" when hash == 0xFE2380B9 => [12],
            "chara/action/mon_sp/m0396/mon_sp002.tmb" when hash == 0x3B94D367 => [52],
            "chara/action/mon_sp/m0396/mon_sp005.tmb" when hash == 0x36B84B51 => [52],
            "chara/action/mon_sp/m0397/mon_sp001.tmb" when hash == 0xB3C396E7 => [26],
            "chara/action/mon_sp/m7102/mon_sp003.tmb" when hash == 0xD583B450 => [60],
            "chara/action/mon_sp/m7102/mon_sp004.tmb" when hash == 0x9C88B880 => [60],
            "chara/action/mon_sp/m7102/mon_sp006.tmb" when hash == 0x693BFE5A => [60],
            "chara/action/mon_sp/m0488/mon_sp004.tmb" when hash == 0x16C0887A => [14],
            "chara/action/mon_sp/m0528/mon_sp003.tmb" when hash == 0xA8A8AC2A => [12],
            "chara/action/mon_sp/m0562/mon_sp019.tmb" when hash == 0x68E4EC72 => [60],
            "chara/action/mon_sp/m0562/mon_sp022.tmb" when hash == 0x0A0D31E5 => [60],
            "chara/action/mon_sp/m0562/mon_sp023.tmb" when hash == 0x487E67C1 => [60],
            "chara/action/mon_sp/m0562/mon_sp031.tmb" when hash == 0xFC113B82 => [60],
            "chara/action/mon_sp/m0565/mon_sp019.tmb" when hash == 0x80A14D52 => [50],
            "chara/action/mon_sp/m0656/mon_sp008.tmb" when hash == 0xB98E3A09 => [50],
            "chara/action/mon_sp/m0674/mon_sp004.tmb" when hash == 0x35A7E378 => [23],
            "chara/action/mon_sp/m0674/mon_sp005.tmb" when hash == 0x600EF72C => [22],
            "chara/action/mon_sp/m0674/mon_sp006.tmb" when hash == 0xD6AACD58 => [23],
            "chara/action/mon_sp/m0674/mon_sp012.tmb" when hash == 0xD3BDF4F8 => [28],
            "chara/action/mon_sp/m0690/mon_sp022.tmb" when hash == 0x09BEBEF0 => [30],
            "chara/action/mon_sp/m0733/mon_sp007.tmb" when hash == 0x75B3803C => [50],
            "chara/action/mon_sp/m0733/mon_sp011.tmb" when hash == 0x42D12AA5 => [50],
            "chara/action/mon_sp/m0733/mon_sp012.tmb" when hash == 0x5007B8DA => [50],
            "chara/action/mon_sp/m0733/mon_sp013.tmb" when hash == 0x5645D030 => [50],
            "chara/action/mon_sp/m0799/mon_sp025.tmb" when hash == 0x53BE198A => [27, 65],
            "chara/action/mon_sp/m0785/mon_sp003.tmb" when hash == 0x2B35BD08 => [60],
            "chara/action/mon_sp/m0821/mon_sp001.tmb" when hash == 0x56C72BE2 => [55],
            "chara/action/mon_sp/m0872/mon_sp012.tmb" when hash == 0x325FEB1B => [47],
            "chara/action/mon_sp/m0905/mon_sp013.tmb" when hash == 0xA969AEC5 => [50],
            "chara/action/mon_sp/m0928/mon_sp011.tmb" when hash == 0xBA6B6589 => [50],
            "chara/action/mon_sp/m0980/mon_sp013.tmb" when hash == 0x1C28AA70 => [50],
            "chara/action/mon_sp/m0980/mon_sp014.tmb" when hash == 0x8C30CDC4 => [35, 50],
            "chara/action/mon_sp/m0980/mon_sp015.tmb" when hash == 0x97BC37D3 => [50],
            "chara/action/mon_sp/m0980/mon_sp026.tmb" when hash == 0xFA42817F => [60],
            _ => Array.Empty<int>(),
        };
}
