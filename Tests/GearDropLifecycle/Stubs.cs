using AdvancedRagdoll;
using CombatSimulator.Animation;
using CombatSimulator.Dev;
namespace CombatSimulator
{
    public sealed class Configuration : IKoStripSettings
    {
        public bool KoStripHead { get; set; }
        public bool KoStripBody { get; set; } = true;
        public bool KoStripHands { get; set; }
        public bool KoStripLegs { get; set; }
        public bool KoStripFeet { get; set; }
        public bool KoStripEars { get; set; }
        public bool KoStripNeck { get; set; }
        public bool KoStripWrists { get; set; }
        public bool KoStripRFinger { get; set; }
        public bool KoStripLFinger { get; set; }
        public ArmorDetachmentTrigger KoStripTrigger { get; set; } = ArmorDetachmentTrigger.OnKo;
        public bool KoStripAllies { get; set; }
        public bool KoStripEnemies { get; set; }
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
        // The model id drawn in a slot, where it is not an ordinary item's (0: nothing worn, the body's underwear).
        public readonly Dictionary<int, ushort> ModelIds = new();
        // Model slots whose item was read and shows only the bare body.
        public readonly HashSet<int> SkinOnly = new();
        internal readonly List<(int Slot, GearKind Kind, string? Hidden)> SpawnKinds = new();
        // What each model slot's mesh covers. Defaults are the skin weights of ordinary items of that slot;
        // a test replaces one (e.g. a necklace model that is really a top with a skirt).
        internal readonly Dictionary<int, Dictionary<string, float>> Covers = new()
        {
            [0] = new() { ["j_kao"] = 1 },
            [1] = new() { ["j_sebo_b"] = 3, ["j_sebo_c"] = 2, ["j_ude_a_l"] = 1, ["j_ude_a_r"] = 1, ["j_kosi"] = 1 },
            [2] = new() { ["j_te_l"] = 3, ["j_te_r"] = 3, ["j_hito_a_l"] = 1, ["j_hito_a_r"] = 1, ["j_naka_a_l"] = 1, ["j_naka_a_r"] = 1, ["j_oya_a_l"] = 1, ["j_oya_a_r"] = 1 },
            [3] = new() { ["j_kosi"] = 2, ["j_asi_a_l"] = 2, ["j_asi_a_r"] = 2, ["j_asi_c_l"] = 1, ["j_asi_c_r"] = 1 },
            [4] = new() { ["j_asi_d_l"] = 2, ["j_asi_d_r"] = 2, ["j_asi_e_l"] = 1, ["j_asi_e_r"] = 1 },
            [5] = new() { ["j_mimi_l"] = 1, ["j_mimi_r"] = 1 },
            [6] = new() { ["j_kubi"] = 2, ["j_sebo_c"] = 1 },
            [7] = new() { ["j_te_l"] = 1, ["j_te_r"] = 1, ["j_ude_b_l"] = 1, ["j_ude_b_r"] = 1 },
            [8] = new() { ["j_kusu_a_r"] = 1 },
            [9] = new() { ["j_kusu_a_l"] = 1 },
        };
        internal GearCoverage.Result ClassifyGear(nint address, int modelSlot)
            => SkinOnly.Contains(modelSlot) ? new GearCoverage.Result { NothingToDetach = true } : GearCoverage.Classify(Covers[modelSlot]);
        internal GearDropOperation? SpawnGearDrop(nint address, string bone, int slot, GearKind kind, string? state,
            string? hiddenOppositeRootBone, bool slideOff = false)
        {
            Spawns.Add((slot, bone));
            SpawnKinds.Add((slot, kind, hiddenOppositeRootBone));
            SpawnModes.Add((slot, slideOff));
            if (++Calls == FailCall) return null;
            var operation = new GearDropOperation(); Operations.Add(operation); return operation;
        }
        public Func<nint, object?>? RagdollFor { get; set; }
        internal bool HasPiecesReadingFrom(nint address) => false;
        internal bool IsGearDropSourceUnchanged(GearDropOperation operation) => SourceUnchanged;
        internal bool CanDetachArmorFrom(nint address) { Judged++; return Detachable; }
        // Stands in for the object-table lookup: the same entity still in that slot.
        internal unsafe bool IsSameLiveActor(nint address, uint objectIndex, uint entityId)
            => ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->ObjectIndex == objectIndex &&
               ((FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject*)address)->EntityId == entityId;
        internal bool HasEquipmentInSlot(nint address, int modelSlot) => Equipped && !GearCoverage.IsEmptySlotModel(ModelIds.GetValueOrDefault(modelSlot, (ushort)103));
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
        public int Warnings;
        public void Info(string message) => Lines.Add(message);
        public void Warning(string message) { Warnings++; Lines.Add(message); }
        public void Warning(Exception exception, string message) { Warnings++; Lines.Add(message); }
    }
}
