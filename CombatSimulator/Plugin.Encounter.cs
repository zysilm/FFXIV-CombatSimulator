using System;
using System.Linq;
using System.Collections.Generic;
using CombatSimulator.Animation;
using CombatSimulator.Core;
using CombatSimulator.Combat;
using CombatSimulator.Npcs;
using CombatSimulator.Spectators;
using CombatSimulator.Voice;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace CombatSimulator;

public sealed unsafe partial class CombatSimulatorPlugin
{
    private EncounterRound? encounter;
    private SimulatedNpc? encounterLead;
    private bool encounterAnnounced;
    private bool? pendingReply;
    private string encounterText = "";
    private float encounterDisplay;
    private bool EncounterHolding => encounter is { Remaining: > 0 };

    private void BeginEncounter()
    {
        ResetEncounter();
        if (!combatEngine.IsActive) { questSession = false; questEngagePending = false; return; }
        if (mainWindow.StartingQuestProfile) questSession = true;
        if (questSession)
        {
            mainWindow.EncounterStatus = "Quest Battle";
            questEngagePending = true;
            return;
        }
        var scene = EncounterPlan.Pick(config.EncounterBackground, Random.Shared);
        mainWindow.EncounterStatus = scene == null ? "Off" : scene.Name + " (opening)";
        log.Info($"Encounter: start background={config.EncounterBackground} scene={scene?.Name ?? "Off"}");
        if (scene == null) return;
        encounter = new(scene);
        encounterText = scene.Challenge;
    }

    private void ResetEncounter()
    {
        reactions.Clear();
        pendingReply = null;
        encounter = null;
        encounterLead = null;
        encounterAnnounced = false;
        mainWindow.EncounterStatus = "Waiting for battle";
        encounterDisplay = 0;
        companionManager.AwaitingEncounterReply = false;
    }

    private void InterruptEncounter()
    {
        if (EncounterHolding) RecordEncounterCombat();
        encounter?.Interrupt();
    }

    private void RecordEncounterCombat()
    {
        mainWindow.EncounterStatus = encounter!.Scene.Name + " (combat)";
        log.Info($"Encounter: combat speaker={encounterLead?.Name ?? "narrator"} boast={encounter.Boasted}");
    }

    private void TickEncounter(float dt)
    {
        if (!combatEngine.IsActive || AreaChange.InProgress || PrivateDirectorActive)
        {
            if (encounter != null) ResetEncounter();
            return;
        }
        encounterDisplay -= Math.Clamp(dt, 0, .25f);
        if (encounter != null)
        {
            if (EncounterHolding && !combatEngine.State.PlayerState.IsAlive) InterruptEncounter();
            if (EncounterHolding && !encounterAnnounced)
            {
                encounterAnnounced = true;
                spectatorController.React(encounter.Scene.Opening);
                spectatorController.EncounterLine(encounter.Scene.Crowd);
            }
            if (EncounterHolding && (encounterLead == null || !encounterLead.IsSpawned ||
                !encounterLead.IsAlive || !npcSpawner.SpawnedNpcs.Contains(encounterLead)))
            {
                encounterLead = npcSpawner.SpawnedNpcs.FirstOrDefault(n => n.IsAlive && n.IsSpawned &&
                    n.IsClientControlled && npcSelector.SelectedNpcs.Contains(n) && !enemyControlController.ControlsNpc(n.Address));
                if (encounterLead is { } actor)
                {
                    log.Info($"Encounter: speaker={actor.Name} patrol/sentry={actor.IsSentry}");
                    if (encounter.Choosing) SpeakEncounter(actor, encounter.Scene.Challenge, encounter.Scene.Emote);
                }
            }
            if (pendingReply is { } boast)
            {
                pendingReply = null;
                AnswerEncounter(boast);
            }
            var held = EncounterHolding;
            encounter.Tick(dt);
            if (held && !EncounterHolding) RecordEncounterCombat();
            if (!EncounterHolding && !encounter.Finished && encounterLead is { IsSpawned: true, IsAlive: true } leadActor)
            {
                var player = combatEngine.State.PlayerState;
                var foe = leadActor.State;
                var danger = player.IsAlive && player.CurrentHp <= player.MaxHp * .25f;
                var shout = encounter.TurningPoint(danger, foe.CurrentHp <= foe.MaxHp * .25f);
                if (shout != null)
                {
                    spectatorController.React(danger ? SpectatorReaction.Alarm : SpectatorReaction.Applause);
                    spectatorController.EncounterLine(shout);
                }
            }
        }
    }

    private void SpeakEncounter(SimulatedNpc actor, string line, uint emote)
    {
        if (AreaChange.InProgress || PrivateDirectorActive || !actor.IsSpawned || !actor.IsAlive ||
            !actor.IsClientControlled || !npcSpawner.SpawnedNpcs.Contains(actor) ||
            enemyControlController.ControlsNpc(actor.Address) || actor.ObjectIndex < 0) return;
        var manager = ClientObjectManager.Instance();
        if (manager == null) return;
        var obj = manager->GetObjectByIndex((ushort)actor.ObjectIndex);
        if (obj == null || (nint)obj != actor.Address) return;
        VoiceBubble.Open(actor.Address, line, 3.2f, log);
        if (emote == 0) return;
        var model = (CharacterBase*)obj->DrawObject;
        if (model == null || model->GetModelType() != CharacterBase.ModelType.Human) return;
        var timeline = spectatorController.ReactionTimeline(emote);
        if (timeline != 0) animationController.EmotePlayer.PlayOneShot((Character*)obj, timeline);
    }

    private void AnswerEncounter(bool boast)
    {
        if (encounter is not { Choosing: true } round) return;
        round.Answer(boast);
        var scene = round.Scene;
        encounterText = boast ? scene.Retort : scene.Reply;
        if (boast && encounterLead != null) SpeakEncounter(encounterLead, scene.Retort, 33);
    }

    private void ResolveEncounter(bool won)
    {
        var reaction = won ? SpectatorReaction.PlayerVictory : SpectatorReaction.PlayerDefeat;
        if (encounter == null || PrivateDirectorActive || AreaChange.InProgress)
        {
            spectatorController?.React(reaction);
            return;
        }
        var result = encounter.Finish(won);
        if (result == null) return;
        var scene = encounter.Scene;
        mainWindow.EncounterStatus = scene.Name + (won ? " (victory)" : " (defeat)");
        log.Info($"Encounter: {mainWindow.EncounterStatus}");
        encounterText = result;
        encounterDisplay = 8;
        if (!won && scene.Opening == SpectatorReaction.Amused) reaction = SpectatorReaction.Amused;
        spectatorController.React(reaction);
        spectatorController.EncounterLine(won ? scene.Cheers : scene.Gasps);
        QueueEncounterReactions(won);
    }

    private readonly List<(Combatant Actor, bool Lead, EncounterReaction Cue)> reactions = new();

    private bool partyWon;

    private void QueueEncounterReactions(bool won)
    {
        reactions.Clear();
        partyWon = won;
        IEnumerable<Combatant> winners = won
            ? companionManager.Companions.Where(c => c.IsSpawned && c.IsAlive && c.Address != 0)
            : npcSelector.SelectedNpcs.Where(n => n.IsAlive && n.IsSpawned && n.Address != 0)
            .OrderByDescending(n => n.Address == combatEngine.LastPlayerKillerAddress)
            .ThenByDescending(n => n == encounterLead);
        foreach (var actor in winners.Take(4))
        {
            var lead = reactions.Count == 0;
            reactions.Add((actor, lead, new EncounterReaction(lead ? .65f : 1f + Random.Shared.NextSingle() * 2f)));
        }
        log.Info($"Encounter: queued {reactions.Count} victory reactions");
    }

    // One-shot blends only. Never take over movement, set a base loop or reset a Grab timeline.
    private void TickEncounterReactions(float dt)
    {
        if (reactions.Count == 0) return;
        var player = Services.ObjectTable.LocalPlayer;
        if (encounter == null || player == null || AreaChange.InProgress || !combatEngine.IsActive ||
            PrivateDirectorActive || (partyWon
                ? npcSelector.SelectedNpcs.Any(n => n.IsAlive && !n.IsSentry)
                : combatEngine.State.PlayerState.IsAlive || companionManager.HasLivingCompanions))
        {
            reactions.Clear();
            return;
        }
        for (int i = reactions.Count - 1; i >= 0; i--)
        {
            var (actor, lead, cue) = reactions[i];
            var controlled = enemyControlController.ControlsNpc(actor.Address);
            bool busy = !actor.IsSpawned || !actor.IsAlive || (actor is SimulatedNpc enemy
                ? !npcSelector.SelectedNpcs.Contains(enemy)
                : !companionManager.Companions.Any(c => c == actor)) ||
                devExperimental.ControlsNpc(actor.Address) || (controlled && enemyControlController.BusyForEncounter);
            if (!cue.Due(dt, busy, lead))
            {
                if (cue.Done)
                {
                    log.Info($"Encounter: yielded {actor.Name} to movement, control or despawn");
                    reactions.RemoveAt(i);
                }
                continue;
            }
            if (cue.Done) reactions.RemoveAt(i);
            if (!Services.ObjectTable.Any(o => o.Address == actor.Address && o.EntityId == actor.SimulatedEntityId))
            {
                log.Info($"Encounter: skipped stale actor {actor.Name}");
                continue;
            }
            var character = (Character*)actor.Address;
            var model = (CharacterBase*)((GameObject*)actor.Address)->DrawObject;
            if (model == null) continue;
            var scene = encounter.Scene;
            if (lead && cue.Played == 1 && encounter.Boasted && actor == encounterLead)
                VoiceBubble.Open(actor.Address, scene.Comeback, 3.2f, log);
            bool human = model->GetModelType() == CharacterBase.ModelType.Human;
            uint emote = partyWon ? (lead && cue.Played == 1 ? 195u : 7u) : lead ? (cue.Played == 1 ? scene.Triumph : scene.FollowUp) : 6u;
            ushort timeline = human ? spectatorController.ReactionTimeline(emote) :
                animationController.SelectModelFlourishTimeline((uint)Math.Max(0, character->ModelContainer.ModelCharaId));
            if (timeline != 0)
            {
                if (human) BodyTypeAnimationFallback.EnsureEmoteFiles(character, timeline);
                animationController.EmotePlayer.PlayOneShot(character, timeline,
                    ((GameObject*)player.Address)->GetGameObjectId().Id);
            }
            log.Info($"Encounter: reaction actor={actor.Name} controlled={controlled} cue={cue.Played} emote={(human ? emote : 0)} timeline={timeline}");
        }
    }

    private void DrawEncounter()
    {
        if (encounter is not { } round || (!EncounterHolding && encounterDisplay <= 0) ||
            PrivateDirectorActive || AreaChange.InProgress || !combatEngine.IsActive) return;
        var scene = round.Scene;
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * new System.Numerics.Vector2(.5f, .72f),
            ImGuiCond.Appearing, new(.5f, .5f));
        ImGui.SetNextWindowSize(new(440, 0), ImGuiCond.Always);
        if (ImGui.Begin(scene.Name + "###CombatSimEncounter", ImGuiWindowFlags.AlwaysAutoResize |
            ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings))
        {
            if (round.Choosing) ImGui.TextWrapped(scene.Premise);
            ImGui.TextWrapped(round.Finished ? encounterText :
                (round.Choosing || round.Boasted ? (encounterLead?.Name ?? "Opponent") : "You") + "  " + encounterText);
            if (round.Choosing)
            {
                if (ImGui.Button(scene.Reply)) pendingReply = false;
                if (ImGui.Button(scene.Boast)) pendingReply = true;
                if (ImGui.Button("Skip dialogue")) InterruptEncounter();
                ImGui.SameLine();
                ImGui.TextDisabled($"Resumes in {Math.Ceiling(round.Remaining)}s");
            }
            if (round.Finished && ImGui.Button("Dismiss")) encounterDisplay = 0;
        }
        ImGui.End();
    }
}
