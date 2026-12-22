using System.Numerics;
using System.Runtime.InteropServices;
using CombatSimulator;
using AdvancedRagdoll;
using CombatSimulator.Animation;
using CombatSimulator.Core;
using CombatSimulator.Dev;
using CombatSimulator.Integration;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

unsafe class Program
{
    static void Check(bool value, string reason) { if (!value) throw new Exception(reason); }
    sealed class Fixture : IDisposable
    {
        public readonly Configuration Config = new();
        public readonly GlamourerIpc Glamour = new();
        public readonly DismembermentController Drops = new();
        public readonly Dalamud.Plugin.Services.Log Log = new();
        public readonly KoStripController Controller;
        public Character* Actor = (Character*)NativeMemory.AllocZeroed((nuint)sizeof(Character));
        CharacterBase* draw = (CharacterBase*)NativeMemory.AllocZeroed((nuint)sizeof(CharacterBase));
        public nint Address => (nint)Actor;
        // An ally or an enemy (another actor than the player), dressed the same way.
        public Character* Other = (Character*)NativeMemory.AllocZeroed((nuint)sizeof(Character));
        CharacterBase* otherDraw = (CharacterBase*)NativeMemory.AllocZeroed((nuint)sizeof(CharacterBase));
        public nint OtherAddress => (nint)Other;
        // What the other actor and the player wear on the body and the legs (model and dyes).
        public const ulong OtherBody = 0x0000_0903_0001_0BB8, OtherLegs = 0x0000_0000_0002_0BB9, PlayerBody = 0x0000_0405_0001_1770;
        public ref ulong Worn(Character* actor, DrawDataContainer.EquipmentSlot slot) => ref actor->DrawData.Equipment(slot).Value;
        public void Commit() { foreach (var piece in Drops.Operations) if (!piece.IsCancelled && !piece.IsCommitted) piece.Ready(); Controller.Tick(.1f); }
        public Fixture()
        {
            Worn(Other, DrawDataContainer.EquipmentSlot.Body) = OtherBody;
            Worn(Other, DrawDataContainer.EquipmentSlot.Legs) = OtherLegs;
            Worn(Actor, DrawDataContainer.EquipmentSlot.Body) = PlayerBody;
            ((GameObject*)Actor)->DrawObject = (DrawObject*)draw;
            draw->SlotCount = 10;
            draw->Models = (FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model**)NativeMemory.AllocZeroed(80);
            // Slot presence only; production controller never dereferences these model pointers.
            draw->Models[1] = (FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model*)1;
            ((GameObject*)Other)->DrawObject = (DrawObject*)otherDraw;
            ((GameObject*)Other)->ObjectIndex = 210;
            ((GameObject*)Other)->EntityId = 0x40000001;
            otherDraw->SlotCount = 10;
            otherDraw->Models = (FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model**)NativeMemory.AllocZeroed(80);
            otherDraw->Models[1] = (FFXIVClientStructs.FFXIV.Client.Graphics.Render.Model*)1;
            Services.ObjectTable.LocalPlayer = new Player { Address = Address };
            Controller = new(Config, Glamour, Drops, Log);
        }
        public void Dispose()
        {
            Controller.Dispose(); Services.ObjectTable.LocalPlayer = null;
            NativeMemory.Free(draw->Models); NativeMemory.Free(draw); NativeMemory.Free(Actor);
            NativeMemory.Free(otherDraw->Models); NativeMemory.Free(otherDraw); NativeMemory.Free(Other);
        }
    }
    static void AllSlots(Configuration config)
        => config.KoStripHead = config.KoStripBody = config.KoStripHands = config.KoStripLegs = config.KoStripFeet =
            config.KoStripEars = config.KoStripNeck = config.KoStripWrists = config.KoStripRFinger = config.KoStripLFinger = true;

    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "cloth-body") { foreach (var path in args.Skip(1)) Seams.BodyModel(path); return; }
        if (args.Length > 0 && args[0] == "cloth-remesh") { Seams.Remesh(args); return; }
        if (args.Length > 1 && args[0] == "tear-width") { Seams.TearWidthModels(args.Skip(1)); return; }
        if (args.Length > 0 && args[0] == "cloth") { foreach (var file in args.Skip(1)) Seams.Cloth(file); return; }
        if (args.Length > 0 && args[0] == "coverage") { Seams.CoverageFiles(args.Skip(1)); return; }
        if (args.Length > 1 && args[0] == "coverage-scan") { foreach (var race in args.Skip(1)) Seams.CoverageScan(race); return; }
        if (args.Length > 0 && args[0] == "skin-scan") { Seams.SkinScan(args.Skip(1)); return; }
        if (args.Length > 0 && args[0] == "cloth-pieces") { Seams.ClothPieces(args.Skip(1).ToArray()); return; }
        if (args.Length > 2 && args[0] == "extract") { Seams.Extract(args[1], args.Skip(2)); return; }
        var tests = new (string, Action)[]
        {
            ("dropped gear is classified by the bones it covers, not by its slot", Seams.CoverageRules),
            ("skin materials are told from an item's own by their path", Seams.SkinMaterials),
            ("a model showing only skin has nothing to detach, an unreadable one keeps the fallback", Seams.SkinOnlyModels),
            ("body skinning and final seam contact", Seams.BodyContact),
            ("torn panels sag, stay attached and settle on contact", Seams.TornCloth),
            ("each tear width opens the cloth wider and finishes, Normal as before", Seams.TearWidths),
            ("fully held clothing follows without solver bodies until a release is required", () => {
                foreach (int count in new[] { 5, 10 })
                foreach (int mode in new[] { 0, 1, 2, 4 })
                for (int pins = 0; pins <= count; pins++)
                    Check(GarmentSlide.CanFollowDirectly(mode,pins,count) == (mode != 4 && pins == count),
                        "wrong garment physics mode");
            }),
            ("loose and slide and catch retain their original limits", () => {
                for (int mode = 0; mode <= 2; mode++)
                {
                    float fraction = 0, speed = 0;
                    var offset = GarmentSlide.Advance(-Vector3.UnitY, mode, 1, 2, ref fraction, ref speed);
                    float limit = mode == 0 ? 0 : mode == 1 ? .056f : .16f;
                    Check(Math.Abs(offset.Y + limit) < .0001f, "slip limit changed");
                }
            }),
            ("slide off follows bent legs and clears ankles", () => {
                foreach (float scale in new[] { .6f, 1.4f })
                foreach (bool lower in new[] { false, true })
                {
                    var hip = Vector3.UnitX * scale;
                    var knee = hip + Vector3.UnitZ * scale;
                    var ankle = knee + Vector3.UnitX * scale;
                    var start = lower ? hip : Vector3.Zero;
                    float progress = 0;
                    var p = start;
                    for (int i = 0; i < 600; i++)
                    {
                        var next = start + GarmentSlide.AlongBody(start, hip, knee, ankle, 0, 1f/60, ref progress);
                        Check(Vector3.Distance(next,p) < .02f, "slide jumped");
                        p = next;
                    }
                    var target = ankle + Vector3.UnitX * scale * .55f;
                    Check(progress == 1 && Vector3.Distance(p,target)<.0001f, "wrong slide endpoint");
                }
            }),
            ("a garment with nothing ticked starts fully worn, any tick keeps exactly the ticked holds", () => {
                string[] top = { "j_kosi", "j_sebo_a", "j_sebo_b", "j_sebo_c", "j_sako_l", "j_ude_a_l", "j_ude_b_l", "j_sako_r", "j_ude_a_r", "j_ude_b_r" };
                string[] lower = { "j_kosi", "j_asi_a_l", "j_asi_b_l", "j_asi_a_r", "j_asi_b_r" };
                foreach (var (kind, all, bones) in new[] { (GearKind.Top, 255, top), (GearKind.Lower, 31, lower) })
                for (int ticked = 0; ticked <= all; ticked++)
                {
                    var (holds, nothing) = GarmentSlide.Holds(ticked, all);
                    Check(nothing == (ticked == 0) && holds == (ticked == 0 ? all : ticked), "wrong holds");
                    int pinned = bones.Count(b => AdvancedRagdoll.Attachment.GarmentTether.IsPinned(
                        FfxivHumanoidProfile.Profile, GearCoverage.GarmentCode(kind), b, holds));
                    Check(nothing ? pinned == bones.Length : pinned > 0, "garment does not start on the body");
                }
                Check(GarmentSlide.Holds(1 << 12, 255) == (255, true), "an unknown bit counted as a hold");
            }),
            ("a garment with nothing ticked comes off when its effects have really finished", Seams.ReleaseAfterEffects),
            ("a garment with nothing ticked still comes off when an effect cannot run", Seams.ReleaseWhenBroken),
            ("every selected slot waits for physical drops, with pairs only for hands and feet", () => {
                using var f = new Fixture();
                f.Config.KoStripHead = f.Config.KoStripLegs = f.Config.KoStripHands = f.Config.KoStripFeet = true;
                f.Config.KoStripEars = f.Config.KoStripNeck = f.Config.KoStripWrists = true;
                f.Config.KoStripRFinger = f.Config.KoStripLFinger = true;
                f.Controller.StripNow(f.Address);
                Check(f.Glamour.Removes == 0 && f.Drops.Calls == 12, "unexpected immediate removal or clone count");
                for (int i = 0; i < 10; i++)
                    Check(f.Drops.Spawns.Count(s => s.Slot == i) == (i is 2 or 4 ? 2 : 1), "wrong piece count");
                // Ordinary items take the path their slot always had (same kind, bone, sides).
                var expected = new (int Slot, GearKind Kind, string Bone, string? Hidden)[]
                {
                    (0, GearKind.Hat, "j_kao", null), (1, GearKind.Top, "j_kosi", null), (3, GearKind.Lower, "j_asi_b_l", null),
                    (2, GearKind.Hands, "j_te_l", "j_ude_a_r"), (2, GearKind.Hands, "j_te_r", "j_ude_a_l"),
                    (4, GearKind.Feet, "j_asi_d_l", "j_asi_a_r"), (4, GearKind.Feet, "j_asi_d_r", "j_asi_a_l"),
                    (5, GearKind.Earrings, "j_kao", null), (6, GearKind.Necklace, "j_kubi", null),
                    (7, GearKind.Bracelets, "j_te_l", null), (8, GearKind.Ring, "j_te_r", null), (9, GearKind.Ring, "j_te_l", null),
                };
                foreach (var (slot, kind, bone, hidden) in expected)
                    Check(f.Drops.SpawnKinds.Contains((slot, kind, hidden)) &&
                          f.Drops.Spawns.Contains((slot, bone)), $"slot {slot} not dropped as {kind} from {bone}");
            }),
            ("a necklace model that covers the torso and a skirt drops as a top", () => {
                using var f = new Fixture(); f.Config.KoStripBody = false; f.Config.KoStripNeck = true;
                f.Drops.Covers[6] = new() { ["j_kosi"] = 28, ["j_sebo_b"] = 17, ["j_sebo_c"] = 4, ["j_sk_f_a_l"] = 8,
                    ["j_sk_f_a_r"] = 8, ["j_sk_b_a_l"] = 7, ["j_sk_b_a_r"] = 7, ["j_asi_a_l"] = 3, ["j_asi_a_r"] = 3 };
                f.Controller.StripNow(f.Address);
                Check(f.Drops.SpawnKinds.SequenceEqual(new[] { (6, GearKind.Top, (string?)null) }) &&
                      f.Drops.Spawns.SequenceEqual(new[] { (6, "j_kosi") }), "torso-skinned necklace not dropped as a top");
                Check(f.Log.Lines.Exists(l => l.Contains("as Top")), "no log of the kind");
            }),
            ("a glove model in the ring slot drops as a pair of gloves", () => {
                using var f = new Fixture(); f.Config.KoStripBody = false; f.Config.KoStripRFinger = true;
                f.Drops.Covers[8] = f.Drops.Covers[2];
                f.Controller.StripNow(f.Address);
                Check(f.Drops.SpawnKinds.Count == 2 && f.Drops.SpawnKinds.All(s => s.Slot == 8 && s.Kind == GearKind.Hands),
                      "glove model in an accessory slot not split into two cloth pieces");
            }),
            // An empty slot draws the body's own underwear (model 0, or 9903 on NPCs): it never comes off.
            ("underwear never comes off the player, on a knockout or on Detach Now", () => {
                foreach (ushort id in new ushort[] { 0, 9903 })
                {
                    using var f = new Fixture(); AllSlots(f.Config);
                    for (var slot = 0; slot < 10; slot++) f.Drops.ModelIds[slot] = id;
                    f.Controller.StripNow(f.Address); f.Controller.StripOnKo(f.Address); f.Commit();
                    Check(f.Drops.Calls == 0 && f.Glamour.Removes == 0 && f.Drops.Writes.Count == 0 && !f.Controller.HasWork, $"model {id} came off");
                    Check(f.Log.Warnings == 0, "warned about an empty slot");
                    // Dressed again: the same knockout trigger works.
                    f.Drops.ModelIds.Clear();
                    f.Controller.StripOnKo(f.Address); f.Commit();
                    Check(f.Drops.Calls == 12 && f.Glamour.Removes == 10, "not detached after dressing");
                }
            }),
            ("underwear never comes off at an HP line, on ragdoll activated, or off allies and enemies", () => {
                foreach (ushort id in new ushort[] { 0, 9903 })
                {
                    using var f = new Fixture(); f.Config.KoStripLegs = f.Config.KoStripAllies = f.Config.KoStripEnemies = true;
                    f.Drops.ModelIds[1] = f.Drops.ModelIds[3] = id;
                    Check(!f.Controller.SlideOffSlot(f.Address, 1) && !f.Controller.SlideOffSlot(f.Address, 3), "an HP line took underwear");
                    f.Controller.StripOtherOnKo(f.OtherAddress, ally: true); f.Controller.Forget(f.OtherAddress);
                    f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                    f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                    f.Controller.RagdollPhysicsStarted = _ => true;
                    f.Controller.StripOnKo(f.Address); f.Controller.Tick(.1f);
                    Check(f.Drops.Calls == 0 && f.Drops.RetireRequests == 0 && f.Drops.Writes.Count == 0 && f.Glamour.Removes == 0 && f.Log.Warnings == 0,
                        $"model {id} came off");
                }
            }),
            ("empty slots are skipped without a warning, worn ones come off", () => {
                using var f = new Fixture(); AllSlots(f.Config);
                foreach (var slot in new[] { 0, 3, 5, 6, 7, 8, 9 }) f.Drops.ModelIds[slot] = 0;
                f.Controller.StripNow(f.Address); f.Commit();
                Check(f.Drops.Spawns.Select(s => s.Slot).Distinct().Order().SequenceEqual([1, 2, 4]) && f.Glamour.Removes == 3 && f.Log.Warnings == 0, "wrong slots");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 3, "wrong slots put back");
            }),
            ("a knockout after the HP lines took everything is still settled once, and again after the reset", () => {
                using var f = new Fixture(); f.Controller.SlideOffSlot(f.Address, 1); f.Commit();
                f.Drops.ModelIds[1] = 0; // what the actor draws once the item is off
                f.Controller.StripOnKo(f.Address); f.Controller.StripNow(f.Address); f.Commit();
                Check(f.Drops.Calls == 1 && f.Glamour.Removes == 1, "the underwear left by the first detachment came off");
                f.Controller.Reset(restoreOutfits: true); f.Drops.ModelIds.Clear();
                Check(f.Glamour.Restores.Count == 1 && f.Glamour.Worn["Body"].Item == 2002, "outfit not put back");
                f.Controller.StripOnKo(f.Address);
                Check(f.Drops.Calls == 2, "not detached in the next fight");
            }),
            // An item that shows only the body (an invisible outfit): nothing to detach either.
            ("a bare slot drops nothing, changes nothing and is no failure", () => {
                using var f = new Fixture(); f.Config.KoStripLegs = true;
                f.Drops.SkinOnly.Add(1); f.Drops.SkinOnly.Add(3);
                f.Controller.StripNow(f.Address); f.Controller.StripOnKo(f.Address);
                for (var i = 0; i < 100; i++) f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 0 && f.Glamour.Removes == 0 && f.Drops.Writes.Count == 0 && !f.Controller.HasWork, "touched a bare slot");
                Check(f.Log.Warnings == 0 && f.Log.Lines.Count(l => l.Contains("nothing to detach")) == 4, "warned, or not one line per slot and request");
                // Dressed again: the same knockout trigger works, nothing was used up.
                f.Drops.SkinOnly.Clear();
                f.Controller.StripOnKo(f.Address); f.Commit();
                Check(f.Drops.Calls == 2 && f.Glamour.Removes == 2, "not detached after dressing");
            }),
            ("a bare slot does not hold up the worn ones", () => {
                using var f = new Fixture(); f.Config.KoStripLegs = f.Config.KoStripFeet = true;
                f.Drops.SkinOnly.Add(1);
                f.Controller.StripOnKo(f.Address); f.Commit();
                Check(f.Drops.Spawns.Count(s => s.Slot == 3) == 1 && f.Drops.Spawns.Count(s => s.Slot == 4) == 2 && f.Drops.Calls == 3 &&
                      f.Glamour.Removes == 2 && f.Glamour.Worn["Body"].Item == 2002, "wrong slots came off");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 2 && !f.Glamour.Restores.Exists(r => r.Slot == "Body"), "restored a slot that never came off");
            }),
            ("a second detachment leaves the body bared by the first alone", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Commit();
                f.Drops.SkinOnly.Add(1); f.Controller.StripNow(f.Address); f.Commit();
                Check(f.Drops.Calls == 1 && f.Glamour.Removes == 1, "dropped the bare body");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 1 && f.Glamour.Restores[0].Item == 2002, "outfit not put back");
            }),
            ("a requested slot that is bare is skipped, and works once dressed", () => {
                using var f = new Fixture(); f.Drops.SkinOnly.Add(1);
                Check(!f.Controller.SlideOffSlot(f.Address, 1) && f.Drops.Calls == 0 && f.Glamour.Removes == 0, "took the bare body");
                Check(f.Controller.SlideOffSlot(f.Address, 3), "legs held up");
                f.Drops.SkinOnly.Clear();
                Check(f.Controller.SlideOffSlot(f.Address, 1), "body not taken once dressed");
            }),
            ("an ally's or enemy's bare slot retires nobody's piece", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true; f.Drops.SkinOnly.Add(1);
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.RetireRequests == 0 && f.Drops.Calls == 0 && f.Drops.Writes.Count == 0 && f.Log.Warnings == 0, "made room for nothing");
                f.Drops.SkinOnly.Clear();
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.RetireRequests == 1 && f.Drops.Calls == 1, "not detached once dressed");
            }),
            ("original remains until rendered clone is ready", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0, "hidden while clone preparing");
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 1 && f.Drops.Operations[0].IsCommitted, "not committed exactly once");
            }),
            ("creation failure preserves outfit and permits retry", () => {
                using var f = new Fixture(); f.Drops.FailCall = 1; f.Controller.StripOnKo(f.Address);
                Check(f.Glamour.Removes == 0, "failed allocation stripped outfit");
                f.Controller.StripOnKo(f.Address); Check(f.Drops.Calls == 2, "once-per-KO guard blocked retry");
            }),
            ("appearance failure cancels and permits another KO attempt", () => {
                using var f = new Fixture(); f.Controller.StripOnKo(f.Address);
                f.Drops.Operations[0].Cancel(); f.Controller.Tick(.1f); f.Controller.StripOnKo(f.Address);
                Check(f.Glamour.Removes == 0 && f.Drops.Calls == 2, "failure hid outfit or poisoned next attempt");
            }),
            ("both gloves must be ready before stripping", () => {
                using var f = new Fixture(); f.Config.KoStripBody = false; f.Config.KoStripHands = true;
                f.Controller.StripNow(f.Address); f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0, "one ready glove stripped pair");
                f.Drops.Operations[1].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 1 && f.Drops.Operations.All(p => p.IsCommitted), "pair not committed together");
            }),
            ("partial paired allocation rolls back", () => {
                using var f = new Fixture(); f.Config.KoStripBody = false; f.Config.KoStripFeet = true;
                f.Drops.FailCall = 2; f.Controller.StripNow(f.Address);
                Check(f.Drops.Operations[0].IsCancelled && f.Glamour.Removes == 0, "orphaned first boot or stripped failed pair");
            }),
            ("one paired appearance failure cancels both pieces", () => {
                using var f = new Fixture(); f.Config.KoStripBody = false; f.Config.KoStripHands = true;
                f.Controller.StripNow(f.Address); f.Drops.Operations[0].Ready(); f.Drops.Operations[1].Cancel();
                f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0 && f.Drops.Operations.All(p => p.IsCancelled), "failed pair partially committed");
            }),
            ("reset cancels preparation and cannot strip afterward", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Controller.Reset(restoreOutfits: true);
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Drops.Operations[0].IsCancelled && f.Glamour.Removes == 0, "late ready callback revived reset request");
            }),
            ("manual detachment works with automatic KO disabled", () => {
                using var f = new Fixture(); f.Config.KoStripTrigger = ArmorDetachmentTrigger.Off;
                f.Controller.StripNow(f.Address); f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 1, "manual preparation was not ticked");
            }),
            ("changed outfit cancels stale preparation", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Drops.SourceUnchanged = false;
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0 && f.Drops.Operations[0].IsCancelled, "stripped newer outfit");
            }),
            ("loading timeout preserves outfit", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Controller.Tick(9);
                Check(f.Glamour.Removes == 0 && f.Drops.Operations[0].IsCancelled, "timeout left pending request");
            }),
            ("logout cancels before dereferencing source", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); Services.ObjectTable.LocalPlayer = null;
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0 && f.Drops.Operations[0].IsCancelled, "committed after logout");
            }),
            ("repeated manual click only prepares once until completion", () => {
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 1, "duplicate pending requests");
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f); f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 2, "completed drop suppressed next manual request");
            }),
            // Allies and enemies: the player's settings, behind their own checkbox.
            ("others need their checkbox and the player's trigger", () => {
                using var f = new Fixture();
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 0, "enemy stripped with Enemies unticked");
                f.Config.KoStripEnemies = true; f.Config.KoStripTrigger = ArmorDetachmentTrigger.Off;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 0, "enemy stripped with the trigger Off");
                f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnKo;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 1, "enemy not stripped on KO");
            }),
            ("allies and enemies are ticked separately", () => {
                using var f = new Fixture(); f.Config.KoStripAllies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 0, "Allies ticked stripped an enemy");
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: true);
                Check(f.Drops.Calls == 1, "ally not stripped");
            }),
            ("a non-humanoid is left alone and judged once", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true; f.Drops.Detachable = false;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 0 && f.Drops.Judged == 1, "non-humanoid stripped or judged on every KO");
            }),
            ("others are not kept stripped in Glamourer and not cloned from its state", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Calls == 0, "an enemy's strip went through Glamourer");
                Check(f.Drops.Writes.Count == 1 && f.Drops.Writes[0] == (f.OtherAddress, DrawDataContainer.EquipmentSlot.Body, 0UL),
                    "enemy slot not removed by a direct write");
            }),
            ("the player's strip still persists in Glamourer and skips the humanoid judge", () => {
                using var f = new Fixture(); f.Controller.StripOnKo(f.Address);
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.PersistentRemoves == 1 && f.Drops.Judged == 0 && f.Drops.RetireRequests == 0,
                    "player path changed");
            }),
            ("another actor in the slot cancels an enemy's preparation", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                ((GameObject*)f.Other)->EntityId = 0x40000002;
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Calls == 0 && f.Drops.Writes.Count == 0 && f.Drops.Operations[0].IsCancelled, "stripped the next actor");
            }),
            ("a recycled address is judged afresh", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                ((GameObject*)f.Other)->EntityId = 0x40000002;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 2 && f.Drops.Judged == 2, "new actor inherited the old one's guard");
            }),
            ("others' drops ask for room under the cap", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.RetireRequests == 1 && f.Drops.LastKeep == KoStripController.MaxOthersDroppedPieces - 1,
                    "no room made for the enemy's piece");
            }),
            ("unequipped slots on others are skipped", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true; f.Drops.Equipped = false;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 0 && f.Glamour.Calls == 0 && f.Drops.Writes.Count == 0, "stripped a slot with no equipment");
            }),
            // "Detach armor": Off / On KO (at the knockout) / On ragdoll activated.
            ("retired switches map to the trigger", () => {
                Check(ArmorDetachmentTriggers.FromRetiredSwitches(false, false) == ArmorDetachmentTrigger.Off, "off");
                Check(ArmorDetachmentTriggers.FromRetiredSwitches(true, false) == ArmorDetachmentTrigger.OnKo, "On KO not kept");
                Check(ArmorDetachmentTriggers.FromRetiredSwitches(false, true) == ArmorDetachmentTrigger.OnRagdollActivated, "on-hit (as saved)");
                Check(ArmorDetachmentTriggers.FromRetiredSwitches(true, true) == ArmorDetachmentTrigger.OnRagdollActivated, "on-hit with KO");
            }),
            ("Off does nothing on a KO", () => {
                using var f = new Fixture(); f.Config.KoStripTrigger = ArmorDetachmentTrigger.Off;
                f.Controller.StripOnKo(f.Address); f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 0 && f.Glamour.Removes == 0, "stripped while Off");
            }),
            ("On KO detaches at the knockout without waiting for the ragdoll", () => {
                using var f = new Fixture(); var asked = 0;
                f.Controller.RagdollPhysicsStarted = _ => { asked++; return false; };
                f.Controller.StripOnKo(f.Address);
                Check(f.Drops.Calls == 1 && asked == 0, "On KO waited for or asked the ragdoll");
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 1 && f.Drops.Operations[0].IsCommitted, "On KO not committed while the ragdoll has not started");
            }),
            ("On ragdoll activated waits for the ragdoll's physics", () => {
                using var f = new Fixture(); f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                var started = false; f.Controller.RagdollPhysicsStarted = a => a == f.Address && started;
                f.Controller.StripOnKo(f.Address);
                for (var i = 0; i < 30; i++) f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 0, "detached before the ragdoll started");
                started = true; f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 1, "not detached when the ragdoll started");
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 1, "not committed");
                f.Controller.StripOnKo(f.Address); f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 1, "second KO stripped again");
            }),
            ("others follow the player's trigger On ragdoll activated", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                var started = false; f.Controller.RagdollPhysicsStarted = a => a == f.OtherAddress && started;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false); f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 0, "enemy detached before its ragdoll");
                started = true; f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 1 && f.Glamour.StateCaptures == 0, "enemy not detached by its ragdoll");
            }),
            ("a wait ends when the trigger changes, the actor changes, or no ragdoll comes", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                var started = false; f.Controller.RagdollPhysicsStarted = _ => started;
                f.Controller.StripOnKo(f.Address); f.Config.KoStripTrigger = ArmorDetachmentTrigger.Off;
                f.Controller.Tick(.1f); f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                started = true; f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 0, "wait survived a trigger change");
                started = false;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                ((GameObject*)f.Other)->EntityId = 0x40000002; f.Controller.Tick(.1f);
                ((GameObject*)f.Other)->EntityId = 0x40000001; started = true; f.Controller.Tick(.1f);
                Check(f.Drops.Calls == 0, "wait survived another actor in the slot");
                using var g = new Fixture(); g.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                var late = false; g.Controller.RagdollPhysicsStarted = _ => late;
                g.Controller.StripOnKo(g.Address); g.Controller.Tick(KoStripController.MaxRagdollWaitSeconds + 1f);
                late = true; g.Controller.Tick(.1f);
                Check(g.Drops.Calls == 0, "wait never expired");
            }),
            ("reset and forget drop a wait", () => {
                using var f = new Fixture(); f.Config.KoStripAllies = true;
                f.Config.KoStripTrigger = ArmorDetachmentTrigger.OnRagdollActivated;
                var started = false; f.Controller.RagdollPhysicsStarted = _ => started;
                f.Controller.StripOnKo(f.Address); f.Controller.StripOtherOnKo(f.OtherAddress, ally: true);
                f.Controller.Forget(f.OtherAddress); f.Controller.Reset(restoreOutfits: true); started = true; f.Controller.Tick(.1f);
                Check(f.Drops.Writes.Count == 0 && f.Glamour.Restores.Count == 0, "put back a slot that never came off");
                Check(f.Drops.Calls == 0, "a dropped wait still detached");
            }),
            ("a revived ally can lose its armour again", () => {
                using var f = new Fixture(); f.Config.KoStripAllies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: true);
                f.Drops.Operations[0].Ready(); f.Controller.Tick(.1f);
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: true);
                Check(f.Drops.Calls == 1, "once-per-actor guard missing");
                f.Controller.Forget(f.OtherAddress);
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: true);
                Check(f.Drops.Calls == 2, "revived ally kept its guard");
            }),
            // What came off is put back on a combat reset and on a revive, on the same live actor only.
            ("a piece follows its body only while the same live actor is in that slot", () => {
                const nint body = 0x1000; const uint entity = 0x40000001;
                Check(GarmentSlide.CanFollowSource(true, body, entity, body, entity, true), "live source not followed");
                Check(!GarmentSlide.CanFollowSource(false, body, entity, body, entity, true), "followed after the session ended");
                Check(!GarmentSlide.CanFollowSource(true, 0, 0, 0, 0, true), "followed no source");
                Check(!GarmentSlide.CanFollowSource(true, body, entity, 0, 0, false), "followed an empty slot");
                Check(!GarmentSlide.CanFollowSource(true, body, entity, 0x2000, entity, true), "followed another object in the slot");
                Check(!GarmentSlide.CanFollowSource(true, body, entity, body, entity + 1, true), "followed a new actor at the recycled address");
                Check(!GarmentSlide.CanFollowSource(true, body, entity, body, entity, false), "followed an actor without a draw object");
            }),
            ("a slot's item and dyes are read from a Glamourer state", () => {
                var worn = new Dictionary<string, (ulong, byte, byte)> { ["Body"] = (40123, 12, 34), ["Legs"] = (GlamourerIpc.Nothing, 0, 0) };
                var state = GlamourerIpc.Encode(worn);
                Check(GlamourStateItems.TryRead(state, "Body", out var item, out var a, out var b) && item == 40123 && a == 12 && b == 34, "body not read");
                Check(GlamourStateItems.TryRead(state, "Legs", out item, out _, out _) && item == GlamourerIpc.Nothing, "large item id not read");
                Check(!GlamourStateItems.TryRead(state, "Head", out _, out _, out _), "read a slot the state does not hold");
                var plain = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"Equipment\":{\"Feet\":{\"ItemId\":5,\"Stain\":1,\"Stain2\":2}}}"));
                Check(GlamourStateItems.TryRead(plain, "Feet", out item, out a, out b) && item == 5 && a == 1 && b == 2, "plain JSON state not read");
                Check(!GlamourStateItems.TryRead(null, "Body", out _, out _, out _) && !GlamourStateItems.TryRead("captured-outfit", "Body", out _, out _, out _)
                    && !GlamourStateItems.TryRead(Convert.ToBase64String(new byte[] { 6, 1, 2, 3 }), "Body", out _, out _, out _), "unreadable state accepted");
            }),
            ("a combat reset puts an enemy's slots back, never through Glamourer", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = f.Config.KoStripLegs = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false); f.Commit();
                Check(f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Body) == 0 && f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Legs) == 0, "not removed");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Body) == Fixture.OtherBody &&
                      f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Legs) == Fixture.OtherLegs, "item or dyes not put back");
                Check(f.Drops.Writes.Count == 4 && f.Glamour.Calls == 0, "wrong writes, or Glamourer asked about an enemy");
                Check(f.Drops.Released.Contains(f.OtherAddress), "pieces still hanging on the re-dressed actor not released");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Drops.Writes.Count == 4, "put back twice");
            }),
            ("a revived ally gets its slots back", () => {
                using var f = new Fixture(); f.Config.KoStripAllies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: true); f.Commit();
                f.Controller.Forget(f.OtherAddress);
                Check(f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Body) == Fixture.OtherBody && f.Glamour.Calls == 0, "revive did not put the slot back");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Drops.Writes.Count == 2, "revive left a record behind");
            }),
            ("nothing is put back on another actor at the address, or without a reset", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false); f.Commit();
                ((GameObject*)f.Other)->EntityId = 0x40000002; // the slot was recycled
                f.Controller.Forget(f.OtherAddress);
                Check(f.Drops.Writes.Count == 1 && f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Body) == 0, "revive path wrote to another actor");
                using var g = new Fixture(); g.Config.KoStripEnemies = true;
                g.Controller.StripOtherOnKo(g.OtherAddress, ally: false); g.Commit();
                ((GameObject*)g.Other)->EntityId = 0x40000002;
                g.Controller.Reset(restoreOutfits: true);
                Check(g.Drops.Writes.Count == 1, "reset wrote to another actor");
                using var h = new Fixture(); h.Config.KoStripEnemies = true;
                h.Controller.StripOtherOnKo(h.OtherAddress, ally: false); h.Commit();
                h.Controller.Reset(restoreOutfits: false);
                h.Controller.Reset(restoreOutfits: true);
                Check(h.Drops.Writes.Count == 1, "a zone change or logout wrote to an actor");
                using var k = new Fixture(); k.Config.KoStripEnemies = true;
                k.Controller.StripOtherOnKo(k.OtherAddress, ally: false); k.Commit();
                Services.ObjectTable.LocalPlayer = null;
                k.Controller.Reset(restoreOutfits: true);
                Check(k.Drops.Writes.Count == 1, "wrote after logout");
            }),
            ("a slot dressed again since is left alone", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false); f.Commit();
                f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Body) = 0x77;
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Worn(f.Other, DrawDataContainer.EquipmentSlot.Body) == 0x77 && f.Drops.Writes.Count == 1, "overwrote a newer piece");
            }),
            ("a combat reset puts the player's slots back one by one", () => {
                using var f = new Fixture(); f.Config.KoStripLegs = true;
                f.Controller.StripOnKo(f.Address); f.Commit();
                Check(f.Glamour.PersistentRemoves == 2 && f.Glamour.Worn["Body"].Item == GlamourerIpc.Nothing, "player not stripped through Glamourer");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 2 && f.Drops.Writes.Count == 0, "not restored slot by slot through Glamourer");
                Check(f.Glamour.Restores.Contains((0, "Body", 2002UL, (byte)7, (byte)9, false)) &&
                      f.Glamour.Restores.Contains((0, "Legs", 2004UL, (byte)3, (byte)0, false)), "wrong item, dyes or flags");
                Check(f.Glamour.Worn["Head"].Item == 2001, "touched a slot that was not removed");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 2, "restored twice");
            }),
            ("a slot the player changed since is not overwritten", () => {
                using var f = new Fixture(); f.Config.KoStripLegs = true;
                f.Controller.StripOnKo(f.Address); f.Commit();
                f.Glamour.Worn["Body"] = (3333, 0, 0);
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 1 && f.Glamour.Restores[0].Slot == "Legs" && f.Glamour.Worn["Body"].Item == 3333,
                    "overwrote the player's own change");
            }),
            ("detaching twice before a reset still restores the outfit", () => {
                using var f = new Fixture();
                f.Controller.StripNow(f.Address); f.Commit();
                f.Controller.StripNow(f.Address); f.Commit();
                Check(f.Glamour.Removes == 2, "second detachment not committed");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 1 && f.Glamour.Restores[0].Item == 2002 && f.Glamour.Restores[0].Stain1 == 7,
                    "restored the bare slot instead of the outfit");
            }),
            ("without Glamourer the player's slot is written and put back directly", () => {
                using var f = new Fixture(); f.Glamour.Available = false;
                f.Controller.StripOnKo(f.Address); f.Commit();
                Check(f.Worn(f.Actor, DrawDataContainer.EquipmentSlot.Body) == 0, "not removed");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Worn(f.Actor, DrawDataContainer.EquipmentSlot.Body) == Fixture.PlayerBody && f.Glamour.Restores.Count == 0, "not put back directly");
            }),
            // One slot on request on the player (SlideOffSlot).
            ("a requested slot slides off, skipping what is not worn or already off", () => {
                using var f = new Fixture(); f.Glamour.Worn["Neck"] = (3001, 0, 0);
                f.Drops.ModelIds[5] = 0;
                Check(!f.Controller.SlideOffSlot(f.Address, 5), "took an empty slot");
                Check(f.Controller.SlideOffSlot(f.Address, 6), "necklace not taken");
                Check(f.Drops.Spawns.Count == 1 && f.Drops.Spawns[0] == (6, "j_kubi") && f.Drops.SpawnModes[0].SlideOff,
                    "necklace not dropped as an accessory, or not sliding off");
                f.Commit();
                Check(f.Controller.SlideOffSlot(f.Address, 3), "legs not taken");
                f.Commit();
                Check(!f.Controller.SlideOffSlot(f.Address, 6) && f.Drops.Calls == 2, "took a removed slot again");
                Check(f.Glamour.PersistentRemoves == 2, "not removed like a knockout's slots");
            }),
            ("a slot still coming off is not taken again", () => {
                using var f = new Fixture();
                Check(f.Controller.SlideOffSlot(f.Address, 1), "body not taken");
                Check(!f.Controller.SlideOffSlot(f.Address, 1), "body taken twice while loading");
                Check(f.Controller.SlideOffSlot(f.Address, 3), "legs not taken while body loads");
                Check(f.Drops.Spawns.Count(s => s.Slot == 1) == 1, "body prepared twice");
            }),
            ("another actor or an unknown slot take nothing", () => {
                using var f = new Fixture();
                Check(!f.Controller.SlideOffSlot(f.OtherAddress, 1), "took a slot off another actor");
                Check(!f.Controller.SlideOffSlot(f.Address, 42), "took an unknown slot");
                Check(f.Drops.Calls == 0 && f.Glamour.Calls == 0, "touched anything");
            }),
            ("a combat reset puts back requested slots", () => {
                using var f = new Fixture();
                f.Controller.SlideOffSlot(f.Address, 1); f.Commit();
                f.Controller.SlideOffSlot(f.Address, 3); f.Commit();
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Contains((0, "Body", 2002UL, (byte)7, (byte)9, false)) &&
                      f.Glamour.Restores.Contains((0, "Legs", 2004UL, (byte)3, (byte)0, false)) && f.Glamour.Restores.Count == 2,
                    "requested slots not put back");
                Check(f.Controller.SlideOffSlot(f.Address, 1), "nothing taken after the reset");
            }),
            ("a knockout does not take slots already requested", () => {
                using var f = new Fixture(); f.Config.KoStripLegs = f.Config.KoStripFeet = true;
                f.Controller.SlideOffSlot(f.Address, 1); f.Commit();       // body off
                f.Controller.SlideOffSlot(f.Address, 3);                   // legs still loading
                f.Controller.StripOnKo(f.Address);
                Check(f.Drops.Spawns.Count(s => s.Slot == 1) == 1 && f.Drops.Spawns.Count(s => s.Slot == 3) == 1,
                    "the knockout took a requested slot again");
                Check(f.Drops.SpawnModes.Count(s => s.Slot == 4 && !s.SlideOff) == 2, "the knockout did not take the rest as configured");
                f.Commit();
                Check(f.Glamour.PersistentRemoves == 3, "wrong removals");
                f.Controller.Reset(restoreOutfits: true);
                Check(f.Glamour.Restores.Count == 3, "not everything put back");
            }),
        };
        foreach (var (name, test) in tests) { test(); Console.WriteLine($"PASS {name}"); }
    }
}
