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
        public Fixture()
        {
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
    static readonly GarmentRegion[] TopRegions =
        { GarmentRegion.Torso, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve, GarmentRegion.Tail };

    // A humanoid skeleton's garment-relevant bones (parents precede children, as in the game's skeletons).
    static (string[] Names, int[] Parents) Skeleton()
    {
        var bones = new (string Name, string? Parent)[]
        {
            ("n_root", null), ("n_hara", "n_root"), ("j_kosi", "n_hara"), ("j_sebo_a", "j_kosi"), ("j_sebo_b", "j_sebo_a"),
            ("j_sebo_c", "j_sebo_b"), ("j_kubi", "j_sebo_c"), ("j_sako_l", "j_sebo_c"), ("j_sako_r", "j_sebo_c"),
            ("j_ude_a_l", "j_sako_l"), ("j_ude_a_r", "j_sako_r"), ("j_ude_b_l", "j_ude_a_l"), ("j_ude_b_r", "j_ude_a_r"),
            ("j_te_l", "j_ude_b_l"), ("j_te_r", "j_ude_b_r"), ("j_asi_a_l", "j_kosi"), ("j_asi_a_r", "j_kosi"),
            ("j_asi_b_l", "j_asi_a_l"), ("j_asi_b_r", "j_asi_a_r"), ("j_sk_f_a_l", "j_kosi"), ("j_sk_f_b_l", "j_sk_f_a_l"),
            ("j_sk_b_a_r", "j_kosi"), ("j_sk_b_b_r", "j_sk_b_a_r"),
        };
        var names = bones.Select(b => b.Name).ToArray();
        var parents = bones.Select(b => b.Parent == null ? -1 : Array.IndexOf(names, b.Parent)).ToArray();
        return (names, parents);
    }

    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "cloth-remesh") { Seams.Remesh(args); return; }
        if (args.Length > 0 && args[0] == "cloth") { foreach (var file in args.Skip(1)) Seams.Cloth(file); return; }
        if (args.Length > 0 && args[0] == "seams")
        {
            var sqpack = args.Length > 1 && !args[1].StartsWith("--") ? args[1] : "C:/Program Files (x86)/SquareEnix/FINAL FANTASY XIV - A Realm Reborn/game/sqpack";
            if (args.Contains("--chest-candidates"))
                foreach (var split in new[] { null, "j_sebo_a", "j_sebo_b", "j_sebo_c" })
                    Seams.Run(sqpack, split, topsOnly: true);
            else
                Seams.Run(sqpack, GarmentBreak.ChestSplitBone, topsOnly: false);
            return;
        }
        var tests = new (string, Action)[]
        {
            ("non-physics stripping stays immediate", () => {
                using var f = new Fixture(); f.Config.KoStripPhysicsDropClothing = false;
                f.Controller.StripNow(f.Address);
                Check(f.Glamour.Removes == 1 && f.Drops.Calls == 0, "non-physics strip changed behavior");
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
                using var f = new Fixture(); f.Controller.StripNow(f.Address); f.Controller.Reset();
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
                Check(f.Glamour.Removes == 1 && f.Glamour.PersistentRemoves == 0 && f.Glamour.StateCaptures == 0,
                    "enemy strip persisted in or captured from Glamourer");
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
                Check(f.Glamour.Removes == 0 && f.Drops.Operations[0].IsCancelled, "stripped the next actor");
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
                Check(f.Drops.Calls == 0 && f.Glamour.Removes == 0, "stripped a slot with no equipment");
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
                f.Controller.Forget(f.OtherAddress); f.Controller.Reset(); started = true; f.Controller.Tick(.1f);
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
            // Break apart (Removed pieces = Break apart): regions, budget, lifecycle.
            ("break apart is off by default: one whole piece", () => {
                using var f = new Fixture(); f.Drops.Regions = TopRegions;
                f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 1 && f.Drops.Spawns[0].Region == GarmentRegion.Whole, "broke apart while off");
            }),
            ("a top breaks into one clone per region, all committed together", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true; f.Drops.Regions = TopRegions;
                f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 4, "not one clone per region");
                var mask = GarmentBreak.RegionMask(TopRegions);
                for (var i = 0; i < 4; i++)
                    Check(f.Drops.Spawns[i].Region == TopRegions[i] && f.Drops.Spawns[i].Mask == mask && f.Drops.Spawns[i].Slot == 1,
                        $"region {i} spawned wrong");
                Check(f.Drops.Spawns[1].Bone == "j_ude_a_l" && f.Drops.Spawns[2].Bone == "j_ude_a_r" && f.Drops.Spawns[0].Bone == "j_kosi",
                    "region attach bones");
                for (var i = 0; i < 3; i++) f.Drops.Operations[i].Ready();
                f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0, "stripped before every region was ready");
                f.Drops.Operations[3].Ready(); f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 1 && f.Drops.Operations.All(o => o.IsCommitted), "regions not committed together");
                Check(f.Log.Lines.Exists(l => l.Contains("breaks apart") && l.Contains("4 region(s)") && l.Contains("setup")),
                    "no break log line");
            }),
            ("one failed region cancels every region and keeps the outfit", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true; f.Drops.Regions = TopRegions;
                f.Controller.StripNow(f.Address); f.Drops.Operations[2].Cancel();
                foreach (var o in f.Drops.Operations) if (!o.IsCancelled) o.Ready();
                f.Controller.Tick(.1f);
                Check(f.Glamour.Removes == 0 && f.Drops.Operations.All(o => o.IsCancelled), "partial break committed");
            }),
            ("a region that cannot be created rolls the break back", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true; f.Drops.Regions = TopRegions; f.Drops.FailCall = 3;
                f.Controller.StripNow(f.Address);
                Check(f.Drops.Operations.Count == 2 && f.Drops.Operations.All(o => o.IsCancelled) && f.Glamour.Removes == 0,
                    "orphaned regions or stripped outfit");
            }),
            ("reset cancels every region", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true; f.Drops.Regions = TopRegions;
                f.Controller.StripNow(f.Address); f.Controller.Reset();
                foreach (var o in f.Drops.Operations) o.Ready();
                f.Controller.Tick(.1f);
                Check(f.Drops.Operations.All(o => o.IsCancelled) && f.Glamour.Removes == 0, "a region survived reset");
            }),
            ("the player's budget: the whole piece when the regions do not fit", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true; f.Drops.Regions = TopRegions;
                f.Drops.Own = GarmentBreak.PlayerCloneBudget - 3;
                f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 1 && f.Drops.Spawns[0].Region == GarmentRegion.Whole, "over the player's budget");
                Check(f.Log.Lines.Exists(l => l.Contains("drops whole")), "no budget log line");
                using var g = new Fixture(); g.Config.KoStripBreakApart = true; g.Drops.Regions = TopRegions;
                g.Drops.Own = GarmentBreak.PlayerCloneBudget - 4;
                g.Controller.StripNow(g.Address);
                Check(g.Drops.Calls == 4, "exactly enough budget did not break");
                using var h = new Fixture(); h.Config.KoStripBreakApart = true; h.Drops.Regions = TopRegions; h.Drops.Free = 3;
                h.Controller.StripNow(h.Address);
                Check(h.Drops.Calls == 1, "broke with too few free clone slots");
            }),
            ("others break within their cap without retiring older pieces for it", () => {
                using var f = new Fixture(); f.Config.KoStripEnemies = true; f.Config.KoStripBreakApart = true;
                f.Drops.Regions = TopRegions; f.Drops.Own = 4;
                f.Controller.StripOtherOnKo(f.OtherAddress, ally: false);
                Check(f.Drops.Calls == 4 && f.Drops.LastKeep == KoStripController.MaxOthersDroppedPieces - 4, "enemy break or its room");
                using var g = new Fixture(); g.Config.KoStripEnemies = true; g.Config.KoStripBreakApart = true;
                g.Drops.Regions = TopRegions; g.Drops.Own = KoStripController.MaxOthersDroppedPieces - 2;
                g.Controller.StripOtherOnKo(g.OtherAddress, ally: false);
                Check(g.Drops.Calls == 1 && g.Drops.LastKeep == KoStripController.MaxOthersDroppedPieces - 1,
                    "a full cap still broke the piece or asked room for regions");
            }),
            ("gloves, boots and hats never break", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true; f.Drops.Regions = TopRegions;
                f.Config.KoStripBody = false; f.Config.KoStripHands = true; f.Config.KoStripHead = true; f.Config.KoStripPhysicsDrop = true;
                f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 3 && f.Drops.Spawns.All(s => s.Region == GarmentRegion.Whole), "a paired piece or hat broke");
            }),
            ("a garment with one region drops whole", () => {
                using var f = new Fixture(); f.Config.KoStripBreakApart = true;
                f.Controller.StripNow(f.Address);
                Check(f.Drops.Calls == 1 && f.Drops.Spawns[0].Region == GarmentRegion.Whole, "one-region garment");
            }),
            // GarmentBreak itself (pure).
            ("bones map to regions by their chain", () => {
                var (names, parents) = Skeleton();
                var top = GarmentBreak.Classify(1, names, parents);
                GarmentRegion At(GarmentRegion[] r, string bone) => r[Array.IndexOf(names, bone)];
                Check(At(top, "j_te_l") == GarmentRegion.LeftSleeve && At(top, "j_ude_a_r") == GarmentRegion.RightSleeve &&
                      At(top, "j_sako_l") == GarmentRegion.Chest && At(top, "j_kubi") == GarmentRegion.Chest &&
                      At(top, "j_sebo_b") == GarmentRegion.Chest && At(top, "j_sebo_a") == GarmentRegion.Torso && At(top, "j_sk_f_b_l") == GarmentRegion.Tail &&
                      At(top, "j_asi_b_l") == GarmentRegion.Torso && At(top, "n_root") == GarmentRegion.Torso, "top classification");
                var legs = GarmentBreak.Classify(3, names, parents);
                Check(At(legs, "j_asi_b_l") == GarmentRegion.LeftLeg && At(legs, "j_asi_a_r") == GarmentRegion.RightLeg &&
                      At(legs, "j_sk_b_b_r") == GarmentRegion.Skirt && At(legs, "j_kosi") == GarmentRegion.Waist &&
                      At(legs, "j_ude_a_l") == GarmentRegion.Waist, "legs classification");
            }),
            ("regions come from how the model's vertices are skinned", () => {
                var (names, parents) = Skeleton();
                int I(string bone) => Array.IndexOf(names, bone);
                // count vertices skinned fully to a bone, plus blended ones (half and half).
                List<GarmentBreak.VertexWeights> Mesh(params (string Bone, int Pure, string? Blend, int Blended)[] parts)
                {
                    var list = new List<GarmentBreak.VertexWeights>();
                    foreach (var (bone, pure, blend, blended) in parts)
                    {
                        for (var i = 0; i < pure; i++) list.Add(new(new[] { I(bone) }, new[] { 1f }));
                        for (var i = 0; i < blended; i++) list.Add(new(new[] { I(bone), I(blend!) }, new[] { .55f, .45f }));
                    }
                    return list;
                }
                var jacket = Mesh(("j_sebo_a", 600, null, 0), ("j_ude_a_l", 80, "j_sako_l", 20), ("j_ude_a_r", 80, "j_sako_r", 20),
                    ("j_sk_f_b_l", 120, "j_kosi", 40));
                var full = GarmentBreak.PlanRegions(1, names, parents, jacket);
                Check(full.SequenceEqual(TopRegions), "jacket: " + string.Join(",", full));
                // A sleeveless top: the arm bones carry a sliver (under 3%) - it stays on the torso.
                var sleeveless = GarmentBreak.PlanRegions(1, names, parents,
                    Mesh(("j_sebo_a", 900, null, 0), ("j_ude_a_l", 10, null, 0), ("j_ude_a_r", 10, null, 0)));
                Check(sleeveless.SequenceEqual(new[] { GarmentRegion.Whole }), "sleeveless top broke: " + string.Join(",", sleeveless));
                // A hem that is mostly blend across the seam stays on the torso.
                var shirt = GarmentBreak.PlanRegions(1, names, parents, Mesh(("j_sebo_a", 600, null, 0),
                    ("j_ude_a_l", 100, null, 0), ("j_ude_a_r", 100, null, 0), ("j_sk_f_a_l", 40, "j_kosi", 120)));
                Check(shirt.SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve }), "shirt");
                var trousers = GarmentBreak.PlanRegions(3, names, parents,
                    Mesh(("j_kosi", 200, null, 0), ("j_asi_b_l", 300, "j_asi_a_l", 50), ("j_asi_a_r", 300, null, 0)));
                Check(trousers.SequenceEqual(new[] { GarmentRegion.Waist, GarmentRegion.LeftLeg, GarmentRegion.RightLeg }), "trousers");
                var skirt = GarmentBreak.PlanRegions(3, names, parents, Mesh(("j_kosi", 100, null, 0),
                    ("j_asi_a_l", 100, null, 0), ("j_asi_a_r", 100, null, 0), ("j_sk_b_b_r", 300, null, 0)));
                Check(skirt.SequenceEqual(new[] { GarmentRegion.Waist, GarmentRegion.LeftLeg, GarmentRegion.RightLeg, GarmentRegion.Skirt }), "skirt");
                // Only the side regions: no anchor piece; a lone side region is no break.
                var legsOnly = GarmentBreak.PlanRegions(3, names, parents, Mesh(("j_asi_a_l", 100, null, 0), ("j_asi_a_r", 100, null, 0)));
                Check(legsOnly.SequenceEqual(new[] { GarmentRegion.LeftLeg, GarmentRegion.RightLeg }), "legs only");
                Check(GarmentBreak.PlanRegions(3, names, parents, Mesh(("j_asi_a_l", 100, null, 0))).SequenceEqual(new[] { GarmentRegion.Whole }), "one leg");
                Check(GarmentBreak.PlanRegions(2, names, parents, jacket).SequenceEqual(new[] { GarmentRegion.Whole }), "gloves");
                // Sleeves (and legs) come off as a pair or not at all.
                var oneDirtySleeve = GarmentBreak.PlanRegions(1, names, parents, Mesh(("j_sebo_b", 600, null, 0),
                    ("j_ude_a_l", 100, null, 0), ("j_ude_a_r", 20, "j_sako_r", 80), ("j_sk_f_b_l", 120, null, 0)));
                Check(oneDirtySleeve.SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.Tail }), "one sleeve: " + string.Join(",", oneDirtySleeve));
                // A side region that is not a piece shows with the anchor.
                var mask = GarmentBreak.RegionMask(shirt);
                Check(GarmentBreak.Effective(GarmentRegion.Tail, mask, 1) == GarmentRegion.Torso &&
                      GarmentBreak.Effective(GarmentRegion.LeftSleeve, mask, 1) == GarmentRegion.LeftSleeve, "effective region");
            }),
            ("only sleeves, legs, tails and skirts tear off; the anchor can hang", () => {
                Check(!GarmentBreak.IsDetached(GarmentRegion.Whole) && !GarmentBreak.IsDetached(GarmentRegion.Torso) &&
                      !GarmentBreak.IsDetached(GarmentRegion.Waist) && GarmentBreak.IsDetached(GarmentRegion.LeftSleeve) &&
                      GarmentBreak.IsDetached(GarmentRegion.Skirt) && GarmentBreak.IsDetached(GarmentRegion.Tail), "detached set");
            }),
            ("hidden bones collapse at the seam joint", () => {
                var (names, parents) = Skeleton();
                int I(string bone) => Array.IndexOf(names, bone);
                var mask = GarmentBreak.RegionMask(TopRegions);
                var (map, rootOf, shown) = GarmentBreak.BuildRegionMap(1, names, parents, mask, GarmentRegion.LeftSleeve);
                Check(shown.SequenceEqual(new[] { I("j_ude_a_l") }), "sleeve roots");
                Check(GarmentBreak.SeamBone(I("j_kosi"), map, rootOf, shown, GarmentRegion.Torso) == I("j_ude_a_l") &&
                      GarmentBreak.SeamBone(I("j_te_r"), map, rootOf, shown, GarmentRegion.Torso) == I("j_ude_a_r") &&
                      GarmentBreak.SeamBone(I("j_sk_f_b_l"), map, rootOf, shown, GarmentRegion.Torso) == I("j_sk_f_a_l"),
                    "sleeve clone seams");
                var torso = GarmentBreak.BuildRegionMap(1, names, parents, mask, GarmentRegion.Torso);
                Check(GarmentBreak.SeamBone(I("j_te_l"), torso.Map, torso.RootOf, torso.ShownRoots, GarmentRegion.Torso) == I("j_ude_a_l"),
                    "torso clone seam");
                var tail = GarmentBreak.BuildRegionMap(1, names, parents, mask, GarmentRegion.Tail);
                Check(tail.ShownRoots.SequenceEqual(new[] { I("j_sk_f_a_l"), I("j_sk_b_a_r") }), "tail roots (one per chain)");
                Check(GarmentBreak.SeamBone(I("j_kosi"), tail.Map, tail.RootOf, tail.ShownRoots, GarmentRegion.Torso) == I("j_kosi"),
                    "with several chain heads an anchor bone stays at its own joint");
            }),
            ("a top's torso splits into chest and belly when both halves hold together", () => {
                var (names, parents) = Skeleton();
                int I(string bone) => Array.IndexOf(names, bone);
                List<GarmentBreak.VertexWeights> Mesh(params (string Bone, int Pure, string? Blend, int Blended)[] parts)
                {
                    var list = new List<GarmentBreak.VertexWeights>();
                    foreach (var (bone, pure, blend, blended) in parts)
                    {
                        for (var i = 0; i < pure; i++) list.Add(new(new[] { I(bone) }, new[] { 1f }));
                        for (var i = 0; i < blended; i++) list.Add(new(new[] { I(bone), I(blend!) }, new[] { .55f, .45f }));
                    }
                    return list;
                }
                var shirt = Mesh(("j_sebo_a", 300, null, 0), ("j_sebo_c", 300, "j_sebo_b", 40), ("j_ude_a_l", 100, null, 0), ("j_ude_a_r", 100, null, 0));
                var plan = GarmentBreak.PlanRegions(1, names, parents, shirt);
                Check(plan.SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.Chest, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve }),
                    "split: " + string.Join(",", plan));
                // Blended across the mid-spine: the halves would be strips; the torso stays whole.
                var blended = GarmentBreak.PlanRegions(1, names, parents, Mesh(("j_sebo_a", 100, "j_sebo_b", 200), ("j_sebo_b", 100, "j_sebo_a", 200),
                    ("j_ude_a_l", 100, null, 0), ("j_ude_a_r", 100, null, 0)));
                Check(blended.SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve }), "blended: " + string.Join(",", blended));
                Check(GarmentBreak.PlanRegions(1, names, parents, shirt, chestSplit: null).SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve }),
                    "no split asked for");
                // Sleeves that are not pieces stay on the chest, and their holds hang it.
                var sleeveless = GarmentBreak.PlanRegions(1, names, parents, Mesh(("j_sebo_a", 300, null, 0), ("j_sebo_c", 300, null, 0),
                    ("j_ude_a_l", 5, null, 0), ("j_ude_a_r", 5, null, 0)));
                Check(sleeveless.SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.Chest }), "torso + chest: " + string.Join(",", sleeveless));
                var chestOnly = GarmentBreak.RegionMask(sleeveless);
                Check(GarmentBreak.Effective(GarmentRegion.LeftSleeve, chestOnly, 1) == GarmentRegion.Chest, "a sleeve that is not a piece goes with the chest");
                Check(GarmentBreak.WillHang(1, GarmentRegion.Chest, chestOnly, b => b == "j_ude_b_l"), "forearm hold hangs the chest");
                // Holds: Collar / Chest (and the shoulder caps) hang the chest, Belly / Waist the belly.
                var mask = GarmentBreak.RegionMask(plan);
                Check(GarmentBreak.WillHang(1, GarmentRegion.Chest, mask, b => b == "j_sebo_c") &&
                      GarmentBreak.WillHang(1, GarmentRegion.Chest, mask, b => b == "j_sebo_b") &&
                      GarmentBreak.WillHang(1, GarmentRegion.Chest, mask, b => b == "j_sako_l") &&
                      !GarmentBreak.WillHang(1, GarmentRegion.Chest, mask, b => b is "j_kosi" or "j_sebo_a"), "chest holds");
                Check(GarmentBreak.WillHang(1, GarmentRegion.Torso, mask, b => b == "j_kosi") &&
                      GarmentBreak.WillHang(1, GarmentRegion.Torso, mask, b => b == "j_sebo_a") &&
                      !GarmentBreak.WillHang(1, GarmentRegion.Torso, mask, b => b is "j_sebo_b" or "j_sebo_c" or "j_sako_l"), "belly holds");
                // Seams: the chest hides the belly at the mid-spine, the belly hides the chest there too; a sleeve
                // hides the chest at its shoulder.
                var positions = new System.Numerics.Vector3[names.Length];
                var chest = GarmentBreak.BuildRegionMap(1, names, parents, mask, GarmentRegion.Chest);
                Check(GarmentBreak.SeamBone(I("j_kosi"), chest.Map, chest.RootOf, chest.ShownRoots, GarmentRegion.Torso) == I("j_sebo_b"), "chest seam");
                var belly = GarmentBreak.BuildRegionMap(1, names, parents, mask, GarmentRegion.Torso);
                Check(GarmentBreak.SeamBone(I("j_kubi"), belly.Map, belly.RootOf, belly.ShownRoots, GarmentRegion.Torso) == I("j_sebo_b"), "belly seam");
                var sleeve = GarmentBreak.BuildRegionMap(1, names, parents, mask, GarmentRegion.LeftSleeve);
                Check(GarmentBreak.SeamBone(I("j_sako_l"), sleeve.Map, sleeve.RootOf, sleeve.ShownRoots, GarmentRegion.Torso,
                    GarmentBreak.HostRegion(1, GarmentRegion.LeftSleeve, mask)) == I("j_ude_a_l"), "sleeve seam on the chest");
                Check(GarmentBreak.AttachBone(GarmentRegion.Chest, "j_kosi") == GarmentBreak.ChestSplitBone, "chest attach bone");
            }),
            ("a garment hangs only by its own held segments; nothing held slides straight off", () => {
                Func<string, bool> None = _ => false, Waist = b => b == "j_kosi", Arms = b => b.StartsWith("j_ude_") || b.StartsWith("j_sako_");
                Check(!GarmentBreak.WillHang(1, GarmentRegion.Whole, 0, None), "nothing held still hangs");
                Check(GarmentBreak.WillHang(1, GarmentRegion.Whole, 0, Waist) && GarmentBreak.WillHang(3, GarmentRegion.Whole, 0, Waist), "whole garment");
                var top = GarmentBreak.RegionMask(TopRegions);
                Check(GarmentBreak.WillHang(1, GarmentRegion.Torso, top, Waist), "torso held at the waist");
                Check(GarmentBreak.WillHang(1, GarmentRegion.Torso, top, Arms), "shoulder caps (Upper arm) hold the torso");
                Check(!GarmentBreak.WillHang(1, GarmentRegion.Torso, top, b => b.StartsWith("j_ude_")), "a torn-off sleeve's hold kept the torso");
                Check(!GarmentBreak.WillHang(1, GarmentRegion.LeftSleeve, top, Arms), "a sleeve hangs");
                var shirtNoSleeves = GarmentBreak.RegionMask(new[] { GarmentRegion.Torso, GarmentRegion.Tail });
                Check(GarmentBreak.WillHang(1, GarmentRegion.Torso, shirtNoSleeves, b => b.StartsWith("j_ude_")), "sleeves on the torso hold it");
                var legs = GarmentBreak.RegionMask(new[] { GarmentRegion.Waist, GarmentRegion.LeftLeg, GarmentRegion.RightLeg });
                Check(!GarmentBreak.WillHang(3, GarmentRegion.Waist, legs, b => b.StartsWith("j_asi_b_")), "shin holds kept the waist");
                Check(!GarmentBreak.WillHang(2, GarmentRegion.Whole, 0, _ => true), "gloves hang");
            }),
            ("chest and belly that both stay on are one piece", () => {
                var split = new[] { GarmentRegion.Torso, GarmentRegion.Chest, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve };
                Check(GarmentBreak.MergeHangingNeighbours(split, (r, _) => true)
                    .SequenceEqual(new[] { GarmentRegion.Torso, GarmentRegion.LeftSleeve, GarmentRegion.RightSleeve }), "both hang: merged");
                Check(GarmentBreak.MergeHangingNeighbours(split, (r, _) => r == GarmentRegion.Torso).SequenceEqual(split), "only the belly hangs: kept");
                Check(GarmentBreak.MergeHangingNeighbours(split, (_, _) => false).SequenceEqual(split), "nothing hangs: kept");
                Check(GarmentBreak.MergeHangingNeighbours(new[] { GarmentRegion.Torso, GarmentRegion.Chest }, (_, _) => true)
                    .SequenceEqual(new[] { GarmentRegion.Whole }), "torso + chest only, both hang: the whole garment");
                Check(GarmentBreak.MergeHangingNeighbours(TopRegions, (_, _) => true).SequenceEqual(TopRegions), "no chest: unchanged");
                // With the real holds: Waist holds the belly, Collar the chest.
                var mask = GarmentBreak.RegionMask(split);
                Func<GarmentRegion, int, bool> Holds(params string[] bones) => (r, m) => GarmentBreak.WillHang(1, r, m, b => bones.Contains(b));
                Check(GarmentBreak.MergeHangingNeighbours(split, Holds("j_kosi", "j_sebo_c")).Count == 3, "waist + collar: merged");
                Check(GarmentBreak.MergeHangingNeighbours(split, Holds("j_kosi")).Count == 4, "waist only: chest tears off");
            }),
            ("budget arithmetic", () => {
                Check(GarmentBreak.Room(free: 10, own: 12, cap: 16) == 4 && GarmentBreak.Room(free: 2, own: 0, cap: 16) == 2 &&
                      GarmentBreak.Room(free: 5, own: 20, cap: 16) == 0, "room");
                Check(GarmentBreak.FitsBudget(4, 4) && !GarmentBreak.FitsBudget(4, 3) && !GarmentBreak.FitsBudget(1, 9), "fits");
            }),
        };
        foreach (var (name, test) in tests) { test(); Console.WriteLine($"PASS {name}"); }
    }
}
