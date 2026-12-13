using AdvancedRagdoll;
using CombatSimulator.Animation;
using CombatSimulator.Dev;
namespace CombatSimulator
{
    public sealed class Configuration
    {
        public bool KoStripHead, KoStripBody = true, KoStripHands, KoStripLegs, KoStripFeet,
            KoStripEars, KoStripNeck, KoStripWrists, KoStripRFinger, KoStripLFinger;
        public CombatSimulator.Dev.ArmorDetachmentTrigger KoStripTrigger = CombatSimulator.Dev.ArmorDetachmentTrigger.OnKo;
        public bool KoStripAllies, KoStripEnemies;
        public float RagdollActivationDelay;
    }
}
namespace CombatSimulator.Core
{
    public static class Services { public static Table ObjectTable = new(); }
    public sealed class Table { public Player? LocalPlayer; }
    public sealed class Player { public nint Address; }
}
namespace CombatSimulator.Integration
{
    public sealed class GlamourerIpc
    {
        // Glamourer's item for an emptied slot (any value that is not a real item).
        public const ulong Nothing = 0xFFFFFF00;
        public int Calls, Removes, PersistentRemoves, StateCaptures;
        public bool Available = true;
        // The one state the stub keeps (the player's): slot name -> item and dyes.
        public readonly Dictionary<string, (ulong Item, byte Stain1, byte Stain2)> Worn = new()
        {
            ["Head"] = (2001, 0, 0), ["Body"] = (2002, 7, 9), ["Hands"] = (2003, 0, 0), ["Legs"] = (2004, 3, 0), ["Feet"] = (2005, 0, 0),
        };
        public readonly List<(int Index, string Slot, ulong Item, byte Stain1, byte Stain2, bool Persist)> Restores = new();
        static readonly Dictionary<byte, string> Names = new()
        {
            [3] = "Head", [4] = "Body", [5] = "Hands", [7] = "Legs", [8] = "Feet",
            [9] = "Ears", [10] = "Neck", [11] = "Wrists", [12] = "RFinger", [14] = "LFinger",
        };
        // The real format: base64 of a version byte and gzip-compressed JSON.
        public static string Encode(IReadOnlyDictionary<string, (ulong Item, byte Stain1, byte Stain2)> worn)
        {
            var json = "{\"FileVersion\":2,\"Equipment\":{" + string.Join(",", worn.Select(w =>
                $"\"{w.Key}\":{{\"ItemId\":{w.Value.Item},\"Crest\":false,\"Apply\":true,\"Stain\":{w.Value.Stain1},\"Stain2\":{w.Value.Stain2}}}")) + "}}";
            using var buffer = new MemoryStream();
            buffer.WriteByte(6);
            using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionMode.Compress, true))
                gzip.Write(System.Text.Encoding.UTF8.GetBytes(json));
            return Convert.ToBase64String(buffer.ToArray());
        }
        public string? GetStateBase64(int index) { Calls++; StateCaptures++; return Available ? Encode(Worn) : null; }
        public bool SetItem(int index, byte slot, ulong item, bool persist = true, byte stain1 = 0, byte stain2 = 0)
        {
            Calls++;
            if (!Available) return false;
            if (item == 0) { Removes++; if (persist) PersistentRemoves++; Worn[Names[slot]] = (Nothing, 0, 0); }
            else { Restores.Add((index, Names[slot], item, stain1, stain2, persist)); Worn[Names[slot]] = (item, stain1, stain2); }
            return true;
        }
    }
}
namespace CombatSimulator.Animation
{
    public sealed class DismembermentController
    {
        internal readonly List<GearDropOperation> Operations = new();
        internal readonly List<(int Slot, string Bone)> Spawns = new();
        internal readonly List<(int Slot, bool SlideOff)> SpawnModes = new();
        public int Calls, FailCall = -1, Judged, RetireRequests, LastKeep = -1;
        public bool SourceUnchanged = true, Detachable = true, Equipped = true;
        // Model slots that render nothing (in addition to Equipped = false for all).
        public readonly HashSet<int> Bare = new();
        internal GearDropOperation? SpawnGearDrop(nint address, string bone, int slot, string? state, bool hideSkin,
            string? hiddenOppositeRootBone, bool slideOff = false)
        {
            Spawns.Add((slot, bone));
            SpawnModes.Add((slot, slideOff));
            if (++Calls == FailCall) return null;
            var operation = new GearDropOperation(); Operations.Add(operation); return operation;
        }
        internal bool IsGearDropSourceUnchanged(GearDropOperation operation) => SourceUnchanged;
        internal bool CanDetachArmorFrom(nint address) { Judged++; return Detachable; }
        // Stands in for the object-table lookup: the same entity still in that slot.
        internal unsafe bool IsSameLiveActor(nint address, uint objectIndex, uint entityId)
            => ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->ObjectIndex == objectIndex &&
               ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->EntityId == entityId;
        internal bool HasEquipmentInSlot(nint address, int modelSlot) => Equipped && !Bare.Contains(modelSlot);
        internal int RetireOldestOthersGearPieces(int keep) { RetireRequests++; LastKeep = keep; return 0; }
        // Direct writes of an equipment slot (model and dyes), applied to the actor's draw data.
        internal readonly List<(nint Address, FFXIVClientStructs.FFXIV.Client.Game.Character.DrawDataContainer.EquipmentSlot Slot, ulong Value)> Writes = new();
        internal readonly List<nint> Released = new();
        internal unsafe void LoadEquipmentModel(nint address, FFXIVClientStructs.FFXIV.Client.Game.Character.DrawDataContainer.EquipmentSlot slot, ulong value)
        {
            Writes.Add((address, slot, value));
            ((FFXIVClientStructs.FFXIV.Client.Game.Character.Character*)address)->DrawData.Equipment(slot).Value = value;
        }
        internal void ReleaseGearDropsFrom(nint address) => Released.Add(address);
    }
}
namespace Dalamud.Plugin.Services
{
    public interface IPluginLog
    {
        void Info(string message);
        void Warning(string message);
        void Warning(Exception exception, string message);
    }
    public sealed class Log : IPluginLog
    {
        public readonly List<string> Lines = new();
        public void Info(string message) => Lines.Add(message);
        public void Warning(string message) => Lines.Add(message);
        public void Warning(Exception exception, string message) => Lines.Add(message);
    }
}
