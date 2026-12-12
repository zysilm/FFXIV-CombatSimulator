using System;
using CombatSimulator.Spectators;

namespace CombatSimulator;

internal sealed record EncounterScene(string Name, string Premise, uint Emote, uint Triumph, uint FollowUp, SpectatorReaction Opening, string Challenge,
    string Reply, string Boast, string Retort, string Crowd, string Win, string Loss,
    string Cheers, string Gasps, string Comeback,
    string PlayerInTrouble, string LeadInTrouble);

internal static class EncounterPlan
{
    // One-shot Emote rows, resolved from the live game sheet. Never raw timeline IDs.
    internal static readonly EncounterScene[] Scenes =
    [
        new("Public duel", "A rival disputes your title in front of the guild. The loser must yield it.",
            8, 122, 21, SpectatorReaction.StoryStarted, "You wear the guild crest. Can you defend it?",
            "Let the guild decide.", "Polish my crest when we're done.", "I'll be wearing it.",
            "Make room in the square!", "The guildmaster pins the crest back on your collar.",
            "Your rival takes the crest from your collar and holds it up for the guild.",
            "Still our champion!", "Someone take down the old banner.", "Who polishes the crest now?",
            "The crest is slipping!", "Watch the challenger stumble!"),
        new("Ambush", "The road is blocked. The bandits want the wages you carry for the miners.",
            2, 21, 8, SpectatorReaction.Alarm, "Put the pay chest down and walk away.",
            "These wages aren't mine to give.", "You'll have to carry me too.", "One more load for the cart.",
            "Get the wagon out of sight!", "Every coin reaches the miners. They save you a place at supper.",
            "The cart rattles away. You have to tell the miners why there's no pay tonight.",
            "Count the bags. They're all here!", "They took the whole chest!", "Room on the cart, just as you asked.",
            "Protect the pay chest!", "They're losing their nerve!"),
        new("Knight's trial", "The order offers one last trial before the gates close for winter.",
            121, 275, 165, SpectatorReaction.StoryStarted, "Show me why I should open these gates.",
            "I ask only a fair trial.", "Keep my seat warm.", "You'll find the steps quite cold.",
            "The marshal is watching.", "The marshal opens the gates and addresses you as a knight.",
            "The gates close. Your name is the only one left on the slate outside.",
            "Make room at the high table!", "A whole winter until the next trial.", "How are those steps?",
            "Stand up straight. The marshal sees you.", "Even the marshal is leaning forward."),
        new("Revenge", "You once spared a challenger. Today they've come back to settle the score.",
            2, 195, 21, SpectatorReaction.Alarm, "I still hear them laughing about our last fight.",
            "Then let's settle this.", "Shall I spare you twice?", "Save that question for yourself.",
            "Those two again? Get back!", "This time you offer a hand. After a long pause, your rival takes it.",
            "Your rival offers you a hand, exactly as you did before. The crowd remembers.",
            "They've finally made peace.", "The tables have turned.", "Shall I spare you?",
            "It's happening the other way round!", "Just like the last time!"),
        new("Arena", "The final bout. Your corner has already hung up a victory banner.",
            195, 122, 6, SpectatorReaction.Applause, "Nice banner. Did you leave room for my name?",
            "Earn it in the ring.", "You can read it from the floor.", "We'll see who gets the better view.",
            "Last bout! Bets closed!", "Your corner pulls you onto their shoulders for a lap of the ring.",
            "The announcer reads the winner's name while your corner quietly folds the banner.",
            "Lift that banner higher!", "I put a week's wages on this!", "Can you read it from down there?",
            "Don't fold that banner yet!", "One more hit! One more!"),
        new("Pursuit", "A warrant bears your likeness. The last ferry is about to leave.",
            24, 24, 8, SpectatorReaction.Alarm, "Step away from the pier. You're coming with us.",
            "I need that ferry.", "Try keeping up.", "You just ran out of road.",
            "Hold the ferry!", "You leap aboard as the last rope drops into the water.",
            "The ferry sails without you. The patrol marches you back past the waiting passengers.",
            "Cast off! Go!", "They caught up at last.", "Too fast for us, were you?",
            "The ferry's pulling away!", "There's a gap in the patrol!"),
        new("Sparring", "A friendly practice match. Whoever loses is on kitchen duty tonight.",
            21, 21, 7, SpectatorReaction.Amused, "Apron ready? There's a mountain of dishes.",
            "Loser washes, winner dries.", "I hope you brought gloves.", "I brought a pair in your size.",
            "Don't break any more plates!", "Your partner ties on the apron and grudgingly hands you the towel.",
            "Your partner rings the dinner bell. The whole company brings you their plates.",
            "Give the winner the first slice!", "I'll bring the pots too.", "Those gloves fit you perfectly.",
            "I'll go find that apron.", "Better start soaking the pans!"),
        new("Last stand", "The village needs time to cross the bridge. You are the rear guard.",
            2, 195, 6, SpectatorReaction.Alarm, "Move aside. We only want the wagons.",
            "Nobody crosses this line.", "You'll never reach the bridge.", "Watch where we plant our flag.",
            "Get the children across!", "The last wagon reaches safety. From the far bank, a hundred hands wave.",
            "The line breaks. The villagers abandon their wagons and flee into the hills.",
            "Everyone made it across!", "Leave the carts! Run!", "That's our flag on your bridge.",
            "A little longer! The last cart's stuck!", "They're falling back! Move the carts!")
    ];

    internal static readonly string[] Choices = ["Off", "Random", .. Array.ConvertAll(Scenes, x => x.Name)];
    internal static EncounterScene? Pick(int setting, Random rng) => setting switch
    {
        1 => Scenes[rng.Next(Scenes.Length)],
        >= 2 when setting < Choices.Length => Scenes[setting - 2],
        _ => null
    };
}

internal sealed class EncounterReaction(float delay)
{
    private float remaining = delay;
    internal int Played { get; private set; }
    internal bool Done { get; private set; }

    internal bool Due(float dt, bool busy, bool leader)
    {
        if (Done) return false;
        if (busy) { Done = true; return false; }
        remaining -= Math.Clamp(dt, 0, .25f);
        if (remaining > 0) return false;
        Played++;
        Done = !leader || Played >= 2;
        remaining = 4.5f;
        return true;
    }
}

internal sealed class EncounterRound(EncounterScene scene)
{
    internal EncounterScene Scene => scene;
    internal float Remaining { get; private set; } = 12;
    internal bool Choosing { get; private set; } = true;
    internal bool Boasted { get; private set; }
    internal bool Finished { get; private set; }

    private bool crowdReacted;

    internal string? TurningPoint(bool playerLow, bool leadLow)
    {
        if (crowdReacted || Remaining > 0 || Finished || (!playerLow && !leadLow)) return null;
        crowdReacted = true;
        return playerLow ? Scene.PlayerInTrouble : Scene.LeadInTrouble;
    }

    internal void Answer(bool boast)
    {
        if (!Choosing) return;
        Choosing = false;
        Boasted = boast;
        Remaining = boast ? 2.8f : 1.5f;
    }

    internal void Tick(float dt)
    {
        Remaining = Math.Max(0, Remaining - Math.Clamp(dt, 0, .25f));
        if (Remaining == 0) Choosing = false;
    }

    internal void Interrupt()
    {
        Remaining = 0;
        Choosing = false;
    }

    internal string? Finish(bool won)
    {
        if (Finished) return null;
        Interrupt();
        Finished = true;
        return won ? Scene.Win : Boasted ? Scene.Comeback + " " + Scene.Loss : Scene.Loss;
    }
}
