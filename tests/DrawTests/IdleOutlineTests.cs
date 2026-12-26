using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using CalamityHunt.Common.Systems;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Guard;
using ZenithFocusLab;
using Terraria;
using Terraria.Graphics;
using Terraria.ModLoader;

namespace DrawTests;

static class IdleOutlineTests
{
    const string Everything = "original, player, begin, tile, tile, end";
    const string NoTiles = "original, player, begin, end";

    public static void Tiles_are_left_out_only_while_the_outline_is_invisible()
    {
        using var game = new OutlineGame().Expect("Active");
        foreach (var (fade, drawn) in new[] { (0f, NoTiles), (0.0099f, NoTiles), (0.01f, Everything), (0.05f, Everything), (1f, Everything), (float.NaN, Everything) })
            Check.Equal(drawn, game.Draw(fade), $"at {fade}");
        Check.Equal((2L, 4L), (IdleOutline.Skipped, IdleOutline.Drawn), "counters");
        Check.Equal(NoTiles, game.Draw(0), "invisible again");
    }

    public static void Switched_off_it_draws_everything()
    {
        using var game = new OutlineGame();
        game.Guard.SetEnabled(IdleOutline.Id, false);
        Check.Equal(Everything, game.Draw(0), "off");
        game.Guard.SetEnabled(IdleOutline.Id, true);
        Check.Equal(NoTiles, game.Draw(0), "on again");
        game.Guard.SetEnabled(IdleOutline.Id, false);
        Check.Equal(Everything, game.Draw(0), "off after a skip");
        Check.Equal(1L, IdleOutline.Skipped, "counted while on");
    }

    public static void Drawing_on_another_thread_keeps_the_hooks_where_they_are()
    {
        using var game = new OutlineGame();
        game.Draw(0);
        Check.Equal(false, game.Guard.GetStatus(IdleOutline.Id).Value.HooksStay, "main thread");
        string drawn = null;
        var thread = new Thread(() => drawn = game.Draw(0));
        thread.Start();
        thread.Join();
        Check.Equal(NoTiles, drawn, "still works");
        Check.Equal(true, game.Guard.GetStatus(IdleOutline.Id).Value.HooksStay, "another thread");
        game.Guard.SetEnabled(IdleOutline.Id, false);
        game.Guard.UpdateHooks();
        Check.Equal(Everything, game.Draw(0), "off by its flag");
        game.Expect("Standby (TurnedOff)");
    }

    public static void A_failure_to_read_the_outline_turns_the_patch_off_and_draws_everything()
    {
        using var game = new OutlineGame();
        Check.Equal(Everything, game.Draw(0, registered: false), "no object");
        game.Expect("AutoDisabled (PatchException: NullReferenceException)");
        Check.Equal(Everything, game.Draw(0), "afterwards");
    }

    /// <summary>What /stlab pixels does for its counterexample. It finds the method by name.</summary>
    public static void The_decision_can_be_replaced_by_a_careless_one()
    {
        using var game = new OutlineGame();
        var decision = typeof(IdleOutline).GetMethod("MaySkip", BindingFlags.Static | BindingFlags.NonPublic);
        using (new Hook(decision, (Func<float, bool> original, float fade) => true || original(fade)))
            Check.Equal(NoTiles, game.Draw(1), "visible, but without tiles");
        Check.Equal(Everything, game.Draw(1), "careful again");
    }

    public static void The_lab_can_switch_the_patch_and_read_its_counter()
    {
        using var game = new OutlineGame();
        var patch = PatchSwitch.Find(game.Guard, IdleOutline.Id);
        Check.Equal((typeof(IdleOutline), "Active", true, true), (patch.Class, patch.Status, patch.IsActive, patch.IsInstalled), "found");
        patch.Set(false);
        Check.Equal(("Standby (TurnedOff)", false, true), (patch.Status, patch.IsActive, patch.IsInstalled), "off");
        game.Draw(0);
        Check.Equal(0L, patch.Skipped, "nothing yet");
        patch.Set(true);
        game.Draw(0);
        Check.Equal(1L, patch.Skipped, "one frame");
        patch.Set(false);
        patch.Restore();
        Check.True(patch.IsActive && patch.Decision("MaySkip") != null, "as before");
        Check.True(PatchSwitch.Find(game.Guard, "stand-in") == null, "no counter, no comparison");
        using var unknown = new OutlineGame(allowUnverified: false);
        Check.True(!PatchSwitch.Find(unknown.Guard, IdleOutline.Id).IsInstalled, "not installed");
    }

    public static void Unknown_code_is_left_alone()
    {
        using var game = new OutlineGame(allowUnverified: false);
        Check.True(game.Status.StartsWith("NotInstalled (UnknownFingerprint: TileEdgeHighlight.CombineTileTargets "), game.Status);
        Check.Equal(Everything, game.Draw(0), "not hooked");
    }

    public static void Without_the_mod_there_is_no_patch()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        Check.True(IdleOutline.Create(guard, _ => null) == null, "nothing to register");
        Check.Equal((0L, 0L), (IdleOutline.Skipped, IdleOutline.Drawn), "counters can still be read");
    }

    public static void Another_mod_without_the_class_is_reported()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(IdleOutline.Create(guard, _ => typeof(string).Assembly));
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        var status = guard.GetStatus(IdleOutline.Id).Value;
        Check.Equal((PatchState.NotInstalled, PatchReason.TargetMissing), (status.State, status.Reason), "status");
        IdleOutline.Clear();
    }

    /// <summary>The patch in a guard, on a stand-in for the mod's class, with a tile batch that writes down what happens.</summary>
    internal sealed class OutlineGame : IDisposable
    {
        public static readonly List<string> Log = [];

        public readonly PatchManager Guard = new(_ => { }, _ => { });

        readonly TileEdgeHighlight _system = new();

        public OutlineGame(bool allowUnverified = true)
        {
            Terraria.Main.tileBatch = (TileBatch)RuntimeHelpers.GetUninitializedObject(typeof(TileBatch));
            // It would try to free something on the graphics card.
            GC.SuppressFinalize(Terraria.Main.tileBatch);
            var begin = new MethodSpec(typeof(TileBatch), "Begin", false, typeof(void));
            Guard.Register(new Patch("stand-in", [], _ => { })
            {
                Wraps = [new Wrap(begin, ((Action<Action<TileBatch>, TileBatch>)Begin).Method, IlFingerprint.Compute(begin.Find()))],
            });
            Guard.Register(IdleOutline.Create(Guard, name => name == "CalamityHunt" ? typeof(TileEdgeHighlight).Assembly : null));
            Guard.ApplySettings(_ => true);
            Guard.Install(new InstallOptions(false, allowUnverified, _ => false));
            Guard.FinishLoading();
            Check.Equal("Active", Guard.GetStatus("stand-in").ToString(), "stand-in");
        }

        public string Status => Guard.GetStatus(IdleOutline.Id).ToString();

        public OutlineGame Expect(string status)
        {
            Check.Equal(status, Status, "status");
            return this;
        }

        public string Draw(float fade, bool registered = true)
        {
            // Two tiles in a world of 200 x 200, and the others are not in it.
            (Terraria.Main.maxTilesX, Terraria.Main.maxTilesY) = (200, 200);
            typeof(ContentInstance<TileEdgeHighlight>).GetProperty("Instance").SetValue(null, registered ? _system : null);
            _system._fade = fade;
            Log.Clear();
            _system.CombineTileTargets(() => Log.Add("original"));
            return string.Join(", ", Log);
        }

        static void Begin(Action<TileBatch> original, TileBatch batch) => Log.Add("begin");

        public void Dispose()
        {
            Guard.Dispose();
            IdleOutline.Clear();
        }
    }

    internal static void Write(string what) => OutlineGame.Log.Add(what);
}
