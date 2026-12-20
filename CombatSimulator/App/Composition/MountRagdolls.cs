// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System;
using System.Collections.Generic;
using System.Text;
using CombatSimulator.Animation;
using CombatSimulator.Core;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace CombatSimulator.Composition;

/// <summary>
/// Mounted death (Ragdoll tab &gt; Mounts &amp; NPCs): when the player dies while mounted, the player's own mount
/// (<c>Character-&gt;Mount.MountObject</c>) gets a ragdoll at once (no delay: a mount has no death animation) and the
/// player is visually dismounted, before the player's own death pipeline runs. The mount ragdolls are kept until the
/// combat reset, a territory change, logout or unload.
/// <para>
/// It also writes one read-only <c>MountCollision:</c> line to dalamud.log when the player's ragdoll builds its
/// collision actors after a mounted death (or while the player is mounted): whether the mount is among them.
/// </para>
/// </summary>
internal sealed unsafe class MountRagdolls : IDisposable
{
    private readonly Configuration config;
    private readonly BoneTransformService boneService;
    private readonly IPluginLog log;
    // Made after this object (Plugin.cs build order), hence the late lookup.
    private readonly Func<Dev.IDevExperimental> optionalModule;
    private readonly Dictionary<nint, RagdollController> ragdolls = new();

    // The mount of the last mounted death, until the player's ragdoll next builds its collision actors.
    private nint diagnosticMount;

    public MountRagdolls(Configuration config, BoneTransformService boneService, IPluginLog log,
        Func<Dev.IDevExperimental> optionalModule)
    {
        this.config = config;
        this.boneService = boneService;
        this.log = log;
        this.optionalModule = optionalModule;
    }

    /// <summary>The mount ragdolls kept, by mount address (read-only, for diagnostics).</summary>
    public IReadOnlyDictionary<nint, RagdollController> Ragdolls => ragdolls;

    /// <summary>CombatEvents.BeforePlayerDeath: the player's death animation is about to start.</summary>
    public void OnBeforePlayerDeath()
    {
        var player = Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return;
        var mountObject = ((Character*)player.Address)->Mount.MountObject;
        if (mountObject == null)
            return;
        var mountAddress = (nint)mountObject;
        diagnosticMount = mountAddress;
        // With NPC collision off the library never asks for collision actors, so the line would not come later.
        if (!config.NpcCollisionActive)
            log.Info($"MountCollision: mounted death, mount=0x{mountAddress:X}, npcCollision=off: the player's ragdoll builds no character colliders.");

        if (!config.EnableRagdoll || !config.EnableMountRagdoll)
        {
            log.Info($"MountRagdoll: mounted death on mount 0x{mountAddress:X}; mount ragdoll off " +
                     $"(EnableRagdoll={config.EnableRagdoll}, EnableMountRagdoll={config.EnableMountRagdoll}).");
            return;
        }

        IReadOnlyList<string> excluded;
        try
        {
            excluded = optionalModule().BeforeMountRagdoll(mountAddress);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "MountRagdoll: optional module step failed; the mount ragdolls whole.");
            excluded = Array.Empty<string>();
        }

        Activate(mountAddress, excluded);
        VisualDismount(player.Address);
        log.Info($"MountRagdoll: ragdolled mount 0x{mountAddress:X} on mounted death ({excluded.Count} bones left out).");
    }

    private void Activate(nint mountAddress, IReadOnlyList<string> excluded)
    {
        if (ragdolls.Remove(mountAddress, out var old))
            old.Dispose();

        // The lightweight controller: the mount's ragdoll needs no other characters as colliders.
        var controller = new RagdollController(boneService, new Animation.Hosting.ConfigRagdollSettings(config), log);
        controller.SetDismemberedBones(excluded);
        controller.Activate(mountAddress, 0f);
        ragdolls[mountAddress] = controller;
    }

    private void VisualDismount(nint playerAddress)
    {
        try
        {
            ((Character*)playerAddress)->SetMode(CharacterModes.Normal, 0);
        }
        catch (Exception ex)
        {
            log.Warning(ex, "MountRagdoll: visual dismount failed.");
        }
    }

    // The mount whose collision surface the player's ragdoll already holds (Exact character & mount collision).
    private nint prewarmedMount;

    /// <summary>
    /// Framework tick: while the player rides with Exact character & mount collision on (Ragdoll tab &gt; Mounts &amp; NPCs), the
    /// player's ragdoll captures the mount's model once, so a mounted death finds its surface ready instead of reading
    /// the model in the frame the player dies (docs/MESH_COLLIDERS.md §3.2).
    /// </summary>
    public void PrewarmMountCollision(RagdollController playerRagdoll)
    {
        if (!config.EnableRagdoll || !config.NpcCollisionActive ||
            config.RagdollNpcCollisionMode != RagdollNpcCollisionMode.Mesh || playerRagdoll.IsActive)
            return;
        var player = Services.ObjectTable.LocalPlayer;
        if (player == null || player.Address == nint.Zero)
            return;
        var mountObject = ((Character*)player.Address)->Mount.MountObject;
        if (mountObject == null)
        {
            prewarmedMount = nint.Zero;
            return;
        }
        var mountAddress = (nint)mountObject;
        if (mountAddress == prewarmedMount || ((GameObjectStruct*)mountObject)->DrawObject == null)
            return;
        prewarmedMount = mountAddress;
        playerRagdoll.PrewarmCharacterCollider(mountAddress);
    }

    /// <summary>Drop every mount ragdoll (combat reset, territory change, logout).</summary>
    public void Clear()
    {
        diagnosticMount = nint.Zero;
        if (ragdolls.Count == 0) return;
        foreach (var controller in ragdolls.Values)
            controller.Dispose();
        ragdolls.Clear();
    }

    public void Dispose() => Clear();

    /// <summary>
    /// Read-only diagnostic, called with the collision actor list the player's ragdoll is about to build (the
    /// library asks once per activation, at its rig build). Logs one <c>MountCollision:</c> line when that follows a
    /// mounted death or the player is mounted right now; otherwise does nothing. Changes nothing.
    /// </summary>
    public void NotePlayerCollisionActors(IReadOnlyList<nint> extraActors)
    {
        try
        {
            var player = Services.ObjectTable.LocalPlayer;
            var playerAddress = player?.Address ?? nint.Zero;
            var currentMount = playerAddress != nint.Zero
                ? (nint)((Character*)playerAddress)->Mount.MountObject
                : nint.Zero;
            var mount = diagnosticMount != nint.Zero ? diagnosticMount : currentMount;
            if (mount == nint.Zero)
                return;
            var afterMountedDeath = diagnosticMount != nint.Zero;
            diagnosticMount = nint.Zero;

            var inExtra = false;
            foreach (var address in extraActors)
                if (address == mount) { inExtra = true; break; }

            // The same enumeration CorpseModule.AddMountCollisionAddresses uses.
            Dalamud.Game.ClientState.Objects.Types.IGameObject? tableEntry = null;
            var tableMounts = 0;
            foreach (var obj in Services.ObjectTable)
            {
                if (obj == null || obj.Address == nint.Zero) continue;
                if (obj.ObjectKind == Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Mount) tableMounts++;
                if (obj.Address == mount) tableEntry = obj;
            }

            ragdolls.TryGetValue(mount, out var mountRagdoll);
            // The raw object is read only while something else vouches that it is alive: it is still the player's
            // mount, the object table holds it, or its ragdoll (which reads it every frame) is active.
            var rawReadable = mount == currentMount || tableEntry != null || mountRagdoll?.IsActive == true;

            var sb = new StringBuilder("MountCollision: ");
            sb.Append(afterMountedDeath ? "mounted death" : "mounted activation");
            sb.Append(", mount=0x").Append(mount.ToString("X"));
            sb.Append(" (player's mount now=0x").Append(currentMount.ToString("X")).Append(')');
            sb.Append(", inExtraColliders=").Append(inExtra ? "yes" : "no");
            sb.Append(", inObjectTable=");
            if (tableEntry != null)
                sb.Append("yes kind=").Append(tableEntry.ObjectKind).Append(" idx=").Append(tableEntry.ObjectIndex);
            else
                sb.Append("no");
            sb.Append(" (table mounts=").Append(tableMounts).Append(')');
            if (rawReadable)
            {
                var go = (GameObjectStruct*)mount;
                sb.Append(", raw kind=").Append(go->ObjectKind).Append(" idx=").Append(go->ObjectIndex);
                var tableLength = Services.ObjectTable.Length;
                if (go->ObjectIndex < tableLength)
                {
                    var atIndex = Services.ObjectTable[go->ObjectIndex];
                    sb.Append(" table[idx]=0x").Append((atIndex?.Address ?? nint.Zero).ToString("X"));
                }
                else
                {
                    sb.Append(" (idx beyond table length ").Append(tableLength).Append(')');
                }
                sb.Append(" drawObject=").Append(go->DrawObject != null ? "yes" : "no");
            }
            sb.Append(", npcCollision=").Append(config.NpcCollisionActive ? "on" : "off");
            sb.Append(", exactCharacterCollision=").Append(config.RagdollNpcCollisionMode == RagdollNpcCollisionMode.Mesh ? "on" : "off");
            sb.Append(", autoSize=").Append(config.RagdollNpcCollisionAutoSize);
            sb.Append(", mountRagdoll=").Append(mountRagdoll == null ? "none"
                : mountRagdoll.IsActive ? (mountRagdoll.PhysicsStarted ? "physics" : "armed") : "inactive");

            // The library builds the extra actors in this order (skipping zero, the ragdoll's own body and repeats)
            // and logs one "Ragdoll: extra actor ... collision" line per actor; it exposes no per-actor shape count.
            sb.Append(", extraOrder=[");
            var seen = new HashSet<nint>();
            var n = 0;
            foreach (var address in extraActors)
            {
                if (address == nint.Zero || address == playerAddress || !seen.Add(address)) continue;
                if (n++ > 0) sb.Append(", ");
                sb.Append(n).Append(":0x").Append(address.ToString("X"));
                if (address == mount) sb.Append("(mount)");
            }
            sb.Append(']');
            if (!config.NpcCollisionActive)
                sb.Append(" (npc collision off: the library builds none of them)");
            log.Info(sb.ToString());
        }
        catch (Exception ex)
        {
            log.Warning(ex, "MountCollision: diagnostic failed.");
        }
    }
}
