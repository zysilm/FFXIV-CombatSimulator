// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;

namespace CombatSimulator.StoryMode;

/// <summary>
/// The vote on story mode. A vote is one request for a small file of the "story-vote" GitHub release, whose download count
/// is the number of votes. Sent only on a click and once per installation; the answer is not read, saved or run.
/// </summary>
internal sealed class StoryVote(IStoryModeSettings config, IPluginLog log) : IDisposable
{
    private const string Address = "https://github.com/zysilm/FFXIV-CombatSimulator/releases/download/story-vote/";

    internal enum State { Open, Sending, Failed, Done }

    private readonly CancellationTokenSource stop = new();
    private Task<bool>? sending;
    private bool failed;

    /// <summary>Called each frame on the draw thread, which is also where a finished vote is saved.</summary>
    internal State Now()
    {
        if (config.StoryModeVoted) return State.Done;
        if (sending is { IsCompleted: true } finished)
        {
            sending = null;
            failed = !finished.Result;
            if (!failed)
            {
                config.StoryModeVoted = true;
                config.Save();
                return State.Done;
            }
        }
        return sending != null ? State.Sending : failed ? State.Failed : State.Open;
    }

    internal void Send(bool remove)
    {
        if (config.StoryModeVoted || sending != null) return;
        sending = Task.Run(() => Request(remove ? "remove.txt" : "keep.txt"));
    }

    private async Task<bool> Request(string file)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var answer = await client.GetAsync(Address + file, HttpCompletionOption.ResponseHeadersRead, stop.Token).ConfigureAwait(false);
            answer.EnsureSuccessStatusCode();
            log.Info("StoryMode: vote sent");
            return true;
        }
        catch (Exception ex)
        {
            log.Warning($"StoryMode: vote not sent: {ex.Message}");
            return false;
        }
    }

    public void Dispose() => stop.Cancel();
}
