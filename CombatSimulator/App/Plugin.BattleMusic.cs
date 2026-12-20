using System;
using CombatSimulator.Core;
using CombatSimulator.Effects;
using Lumina.Excel.Sheets;

namespace CombatSimulator;

public sealed unsafe partial class CombatSimulatorPlugin
{
    private uint musicBattle;
    private int ownedSong;
    private bool musicAttempted, musicFinished;

    private void ResetBattleMusic()
    {
        ReleaseBattleMusic();
        musicAttempted = musicFinished = false;
        if (!combatEngine.IsActive) musicBattle = 0;
    }

    private int CurrentSong() => pluginInterface.GetIpcSubscriber<int>("Orch.CurrentSong").InvokeFunc();
    private bool PlaySong(int id) => pluginInterface.GetIpcSubscriber<int, bool>("Orch.PlaySong").InvokeFunc(id);

    // PlaySong(0) also stops a playlist. The public current-song IPC does not
    // distinguish an override from ambient audio, so check ownership first.
    private static bool HasMusicOverride()
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!string.Equals(a.GetName().Name, "orchestrion", StringComparison.OrdinalIgnoreCase)) continue;
            var manager = a.GetType("Orchestrion.Audio.BGMManager");
            if (manager?.GetProperty("PlayingSongId")?.GetValue(null) is int id && id != 0) return true;
            if (a.GetType("Orchestrion.Audio.PlaylistManager")?.GetProperty("IsPlaying")?.GetValue(null) is true) return true;
        }
        return false;
    }

    private void ReleaseBattleMusic()
    {
        var id = ownedSong;
        ownedSong = 0;
        if (id == 0) return;
        try
        {
            // Do not stop a track the user selected after battle started.
            if (CurrentSong() == id) PlaySong(0);
        }
        catch (Exception ex) { log.Warning(ex, "BattleMusic: Orchestrion unavailable during cleanup"); }
    }

    private void TickBattleMusic(bool loggedIn)
    {
        if (!loggedIn || !combatEngine.IsActive || musicFinished || !config.AutomaticBattleMusic)
        {
            ReleaseBattleMusic();
            if (!config.AutomaticBattleMusic) musicAttempted = false;
            return;
        }
        if (musicAttempted || AreaChange.InProgress) return;
        foreach (var enemy in npcSelector.SelectedNpcs)
        {
            if (!enemy.IsEngaged || !enemy.State.IsAlive) continue;
            musicAttempted = true;
            try
            {
                if (!pluginInterface.GetIpcSubscriber<int>("Orch.CurrentSong").HasFunction ||
                    !pluginInterface.GetIpcSubscriber<int, bool>("Orch.PlaySong").HasFunction) return;
                var zones = Services.DataManager.GetExcelSheet<TerritoryType>();
                if (zones.GetRowOrDefault(clientState.TerritoryType) is not { } current) return;
                var songs = Services.DataManager.GetExcelSheet<BGM>();
                var situations = Services.DataManager.GetExcelSheet<BGMSituation>();
                var id = (int)BattleMusicSelection.Choose(musicBattle, current, zones,
                    i => songs.GetRowOrDefault(i), i => situations.GetRowOrDefault(i),
                    i => Services.DataManager.GetExcelSheet<InstanceContent>().GetRowOrDefault(i));
                var before = CurrentSong();
                if (id == 0 || before == id || HasMusicOverride()) return;
                if (PlaySong(id) && CurrentSong() == id) ownedSong = id;
                log.Info($"BattleMusic: battle={musicBattle} zone={current.RowId} previous={before} requested={id} playing={ownedSong}");
            }
            catch (Exception ex) { log.Warning(ex, "BattleMusic: could not start Orchestrion"); }
            return;
        }
    }
}
