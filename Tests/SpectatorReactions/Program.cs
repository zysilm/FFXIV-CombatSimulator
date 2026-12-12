// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using CombatSimulator;
using CombatSimulator.Core;
using CombatSimulator.Spectators;

int checks = 0;
void Check(bool condition, string reason) { checks++; if (!condition) throw new Exception(reason); }

// Outcome-aware chatter pool.
foreach (var friendly in new[] { false, true })
foreach (var enemy in new[] { false, true })
    Check(SpectatorReactionPlan.ResolveOutcomePool(false, friendly, enemy, true, true) == SpectatorOutcomePool.Decisive,
        "With the flag off the decisive pool must be used exactly as before");
Check(SpectatorReactionPlan.ResolveOutcomePool(true, true, false, true, true) == SpectatorOutcomePool.Victory,
    "Player side standing, enemies down: victory pool");
Check(SpectatorReactionPlan.ResolveOutcomePool(true, false, true, true, true) == SpectatorOutcomePool.Defeat,
    "Player side down, enemy standing: defeat pool");
Check(SpectatorReactionPlan.ResolveOutcomePool(true, false, false, true, true) == SpectatorOutcomePool.Decisive,
    "A mutual wipe has no winner");
Check(SpectatorReactionPlan.ResolveOutcomePool(true, true, false, false, true) == SpectatorOutcomePool.Decisive &&
      SpectatorReactionPlan.ResolveOutcomePool(true, false, true, true, false) == SpectatorOutcomePool.Decisive,
    "An empty outcome pool must fall back to the decisive pool instead of going silent");

// Reaction pools.
foreach (var reaction in Enum.GetValues<SpectatorReaction>())
{
    var pool = SpectatorReactionPlan.Pool(reaction);
    Check(pool.Count >= 3 && pool.All(e => e.EmoteId != 0 && e.Weight > 0f), $"{reaction} needs a varied usable pool");
    Check(WeightedPick.Pick(pool, e => e.Weight, 0.5) >= 0, $"{reaction} must always yield a pick");
}
var victoryIds = SpectatorReactionPlan.Pool(SpectatorReaction.PlayerVictory).Select(e => e.EmoteId).ToHashSet();
var defeatIds = SpectatorReactionPlan.Pool(SpectatorReaction.PlayerDefeat).Select(e => e.EmoteId).ToHashSet();
Check(!victoryIds.Contains(32) && !defeatIds.Contains(6) && !defeatIds.Contains(7),
    "A defeat must never be applauded and a win must not read as shock");
Check(SpectatorReactionPlan.ResponseChance is > 0 and < 1 && SpectatorReactionPlan.MaxResponseDelay > 0f,
    "Reactions must be partial and staggered");
Check(SpectatorReactionPlan.CreateDefaultVictoryLines().Count > 0 && SpectatorReactionPlan.CreateDefaultDefeatLines().Count > 0 &&
      SpectatorReactionPlan.CreateDefaultVictoryLines().All(l => l.Length is > 0 and <= 180),
    "Default outcome lines must be present and within the bubble limit");
Check(!ReferenceEquals(SpectatorReactionPlan.CreateDefaultVictoryLines(), SpectatorReactionPlan.CreateDefaultVictoryLines()),
    "Defaults must be fresh lists so config edits cannot mutate them");

var rng = new Random(9);
Check(EncounterPlan.Pick(0, rng) == null && EncounterPlan.Pick(-1, rng) == null &&
      EncounterPlan.Pick(999, rng) == null, "Unknown backgrounds stay off");
Check(EncounterPlan.Pick(1, rng) != null, "Random encounter");
for (int i = 0; i < EncounterPlan.Scenes.Length; i++)
{
    var scene = EncounterPlan.Scenes[i];
    Check(EncounterPlan.Pick(i+2, rng) == scene && scene.Emote > 0, scene.Name);
    Check(scene.Triumph > 0 && scene.FollowUp > 0 && scene.Triumph != scene.FollowUp, "Distinct victory motions");
    var round = new EncounterRound(scene);
    Check(round.TurningPoint(true, false) == null, "No mid-fight line during intro");
    round.Answer(true);
    round.Answer(false);
    Check(round.Boasted && !round.Choosing && round.Remaining > 0, "Reply must latch");
    round.Interrupt();
    Check(round.TurningPoint(false, true) == scene.LeadInTrouble && round.TurningPoint(true, false) == null,
        "Only one crowd interruption per round");
    Check(round.Remaining == 0 && round.Finish(false)!.Contains(scene.Comeback), "Defeat callback");
    Check(round.Finish(true) == null, "No duplicate outcome");
    var fresh = new EncounterRound(scene);
    for (int j = 0; j < 50; j++) fresh.Tick(.25f);
    Check(!fresh.Choosing && fresh.Remaining == 0 && fresh.Finish(true) == scene.Win, "Timeout and victory");
    var quiet = new EncounterRound(scene);
    quiet.Answer(false);
    Check(quiet.Finish(false) == scene.Loss, "No unearned taunt");
}

var leader = new EncounterReaction(.4f);
Check(!leader.Due(.25f, false, true) && leader.Due(.25f, false, true), "Wait for control handover");
for (int i = 0; i < 17; i++) Check(!leader.Due(.25f, false, true), "Space out victory gestures");
Check(leader.Due(.25f, false, true) && leader.Done && !leader.Due(.25f, false, true), "Leader stops after two");
var crowd = new EncounterReaction(0);
Check(crowd.Due(.1f, false, false) && crowd.Done, "Supporters only cheer once");
var interrupted = new EncounterReaction(0);
Check(interrupted.Due(.1f, false, true) && !interrupted.Due(.1f, true, true) && interrupted.Done,
    "Manual movement or grab cancels second cue");
var busy = new EncounterReaction(0);
Check(!busy.Due(.1f, true, true) && busy.Done, "Never start over an active grab");

Console.WriteLine($"Passed {checks} spectator reaction checks.");
