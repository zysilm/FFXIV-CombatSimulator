// This Source Code Form is subject to the terms of the Mozilla Public License, v. 2.0.
namespace CombatSimulator;

public partial class Configuration
{
    /// <summary>Current loaded visible triangle surfaces replace structural ragdoll proxies.
    /// Unsupported regions retain explicit legacy fallbacks and report their source diagnostics.</summary>
    public bool RagdollMeshVolumes { get; set; } = false;
    /// <summary>Weapons collide with the cached body surface even while ragdoll bodies keep their
    /// lightweight volumes. Only weapon contacts use it, at a coarse collision LOD. Costs a surface capture, so default off.</summary>
    public bool WeaponBodyMeshContacts { get; set; } = false;
    public const float WeaponBodyMeshLodToleranceMm = AdvancedRagdoll.RagdollTuning.WeaponBodyMeshLodToleranceMm;
    public int RagdollMeshContactQuality { get; set; } = 50;
    public bool RagdollMeshCollisionLod { get; set; } = true;
    public float RagdollMeshLodToleranceMm { get; set; } = 5.5f;
    [Newtonsoft.Json.JsonIgnore]
    public int RagdollMeshCacheRevision { get; private set; }
    public void RefreshRagdollMeshCache() => RagdollMeshCacheRevision = unchecked(RagdollMeshCacheRevision + 1);
}
