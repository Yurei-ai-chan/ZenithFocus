using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using CalamityHunt.Common.Systems;
using GuardTests;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using ZenithFocusLab;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace DrawTests;

/// <summary>/stlab threads: tools/ab-run.ps1 decides with it whether hooks may be moved.</summary>
static class ThreadCountTests
{
    const string Outline = "TileEdgeHighlight.CombineTileTargets";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void A_method_without_a_counter_is_not_reported_as_fine()
    {
        try
        {
            ThreadCount.Install([("new-patch", typeof(Main).GetMethod("DoUpdate", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))]);
            Check.Equal("threads UNKNOWN: ThreadCount has no counter for Main.DoUpdate (new-patch)", ThreadCount.Report()[0], "first line");
        }
        finally
        {
            ThreadCount.Remove();
        }
    }

    /// <summary>Fails when a new patch hooks a method that ThreadCount does not know. That also tries the signatures.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Every_method_a_patch_hooks_is_counted()
    {
        using var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(NullProbe.Create(guard));
        guard.Register(HitFilter.Create(guard, _ => { }));
        guard.Register(SectionPatch.Create(guard));
        guard.Register(IdleOutline.Create(guard, _ => typeof(TileEdgeHighlight).Assembly));
        guard.Register(ArenaCull.Create(guard, _ => typeof(TileEdgeHighlight).Assembly));
        List<string> installed = [];
        if (ShadowScan.Create(guard, CodeOf) is { } shadowScan)
        {
            guard.Register(shadowScan);
            installed.Add("hasInfernumGlobalProj|19_0 (shadow-scan)");
        }
        if (MusicScan.Create(guard, CodeOf, []) is { } musicScan)
        {
            guard.Register(musicScan);
            installed.Add("BaseMusicSceneEffect.SetSceneEffect (music-scan)");
            if (CodeOf("CalamityTouhouMusic") != null)
                installed.Add("BaseBossScene.SetSceneEffect (music-scan)");
        }
        if (LumenylScan.Create(guard, CodeOf) is { } lumenylScan)
        {
            guard.Register(lumenylScan);
            installed.Add("TileLightingSystem.UpdateUI (lumenyl-scan)");
        }
        if (HiddenPlayer.Create(guard, CodeOf) is { } hiddenPlayer)
        {
            guard.Register(hiddenPlayer);
            installed.Add("PlayerPostProcessingShaderSystem.UpdateTargets (hidden-player)");
        }
        foreach (var (id, methods) in new[]
        {
            (TypeFirst.GoozmaId, "LobotomizeAstrageldon.PreAI"), (TypeFirst.OldDukeId, "FUCKYOUOLDDUKESystem.KillOldDukeWrapper"), (LookupOnce.BossId, "CalamityGlobalNPC.ResetEffects"),
            (LookupOnce.IconId, "DoGPhase1HeadBehaviorOverride.RedefineMapSlotConditions"), (DashCooldowns.Id, "GlobalNPCOverrides.PreAI|DoGPhase1BodyBehaviorOverride.KillUnbalancedDebuffs"),
        })
        {
            if (EnemyHandlerTests.EnemyGame.Create(id, guard, CodeOf) is not { } patch)
                continue;
            guard.Register(patch);
            installed.AddRange(methods.Split('|').Select(method => $"{method} ({id})"));
        }
        foreach (var (id, methods) in new[]
        {
            (ColosseumCheck.Id, "LostColosseum_Aftermath.IsSceneEffectActive"), (EntropyShots.Id, "WelkingShieldGProj.PreAI"),
            (SegmentSprites.Id, "DoGPhase1BodyBehaviorOverride.PreDraw|DoGPhase1TailBehaviorOverride.PreDraw"),
            (ClearRain.Id, "LoopingTextureForeground.Draw|NuclearTorrentForeground.PostDraw"),
        })
        {
            if (QuietTests.World.Create(id, guard, CodeOf) is not { } patch)
                continue;
            guard.Register(patch);
            installed.AddRange(methods.Split('|').Select(method => $"{method} ({id})"));
        }
        foreach (var patch in FocusTests.CreateAll(guard).Append(NoBuffs.Create(guard, CodeOf)).Where(patch => patch != null))
        {
            guard.Register(patch);
            string[] methods = patch.Id switch
            {
                FightFirst.Id => ["WorldGen.UpdateWorld_Inner"], LaterGrowth.CalamityId => ["WorldMiscUpdateSystem.HandleTileGrowth"], FewerChecks.MusicId => ["MusicFlags.PreUpdate"],
                FewerChecks.QuestsId => ["QLPlayer.PostUpdate"],
                _ => ["CEDoTGlobalNPC.PostAI", "OniMeiNPCEffects.PostAI", "EDamageOverTimeNPC.UpdateLifeRegen"],
            };
            installed.AddRange(methods.Select(method => $"{method} ({patch.Id})"));
        }
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, true, _ => false));
        foreach (var status in guard.GetStatuses())
            Check.Equal("Standby (StillLoading)", status.ToString(), status.Id);
        var draw = typeof(Main).GetMethod("DoDraw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var before = (Main.gameMenu, Main.menuMode);
        try
        {
            ThreadCount.Install(PatchSwitch.HookedMethods(guard).Append(("ZenithFocusLab", draw)));
            string report = string.Join("\n", ThreadCount.Report());
            Check.True(report.StartsWith("threads OK"), report);
            Check.True(report.Contains("since the last time 0 and 0 (only counted after /stlab threads all)"), "recordings without ab-run.ps1 stay fair: " + report);
            Check.True(!DetourManager.GetDetourInfo(typeof(Projectile).GetMethod("Colliding")).IsDetoured, "really not hooked");
            foreach (string method in new[] { "Projectile.Damage (hit-filter)", "Projectile.Colliding (hit-filter)", "NPC.VanillaAI (null-probe)", "ProjectileLoader.ProjectileAI (null-probe)",
                Outline + " (idle-outline)", "ScalArenaMetaball.DrawInstances (arena-cull)", "Main.DoDraw (ZenithFocusLab)" }.Concat(installed))
                Check.True(report.Contains(method + ": ") && !report.Contains(method + ": only"), method + " in\n" + report);
            Check.True(report.Contains("Projectile.Damage_GetHitbox (hit-filter): only called by Projectile.Damage"), report);
            Check.True(!report.Contains("SectionTileFrame"), "section-spread hooks nothing");
            ThreadCount.SectionsAreTimed = true;
            Check.True(string.Join("\n", ThreadCount.Report()).Contains("WorldGen.SectionTileFrame (ZenithFocusLab): 0 calls"), "while /stlab sections has its hook in place");
            Check.True(DetourManager.GetDetourInfo(draw).IsDetoured, "really hooked");

            Main.gameMenu = true;
            Main.menuMode = MenuID.Title;
            Check.True(ThreadCount.Set(true) && !DetourManager.GetDetourInfo(typeof(Projectile).GetMethod("Colliding")).IsDetoured, "ab-run.ps1 moves no hook before it knows more");
            Check.True(ThreadCount.Set(true, all: true) && DetourManager.GetDetourInfo(typeof(Projectile).GetMethod("Colliding")).IsDetoured, "all of them");
            Check.True(!string.Join("\n", ThreadCount.Report()).Contains("only counted after"), "counted now");

            // /stlab types would time the two inside of the AIs.
            Action putBack = ThreadCount.PauseAis();
            Check.Equal((false, false, true), CountedAis(), "only those two go");
            putBack();
            Check.Equal((true, true, true), CountedAis(), "and come back");

            // Here the counters are not in an assembly called ZenithFocusLab. RealTargetTests tries hit-filter with that, and
            // LumenylScanTests the other one.
            guard.FinishLoading();
            foreach (var status in guard.GetStatuses().Where(status => status.Id is not (HitFilter.Id or LumenylScan.Id)))
                Check.Equal("Active", status.ToString(), status.Id + " with the counters in place");
        }
        finally
        {
            ThreadCount.SectionsAreTimed = false;
            ThreadCount.Remove();
            (Main.gameMenu, Main.menuMode) = before;
        }
        Check.True(!DetourManager.GetDetourInfo(draw).IsDetoured, "nothing left behind");
        guard.Dispose();
        HitFilter.Clear();
        NullProbe.Clear();
        IdleOutline.Clear();
        ArenaCull.Clear();
        ShadowScan.Clear();
        QuietTests.World.ClearAll();
        LumenylScan.Clear();
        HiddenPlayer.Clear();
        TypeFirst.Clear();
        LookupOnce.Clear();
        DashCooldowns.Clear();
        FocusTests.ClearAll();

        static Assembly CodeOf(string mod) => InstalledMods.Find(mod)?.Code;

        static (bool Projectile, bool Npc, bool Damage) CountedAis() => (IsCounted(typeof(ProjectileLoader).GetMethod("ProjectileAI")), IsCounted(typeof(NPC).GetMethod("VanillaAI")), IsCounted(typeof(Projectile).GetMethod("Damage")));

        // The patches use edits, so any plain hook is a counter.
        static bool IsCounted(MethodInfo method) => DetourManager.GetDetourInfo(method).Detours.Any();
    }

    /// <summary>The last one, because a call from another thread is not forgotten.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Calls_are_counted_by_thread_with_and_without_the_patch()
    {
        using var game = new IdleOutlineTests.OutlineGame();
        var before = (Main.gameMenu, Main.menuMode);
        try
        {
            ThreadCount.Install(PatchSwitch.HookedMethods(game.Guard).Where(each => each.Item1 == IdleOutline.Id));
            game.Expect("Active");
            Check.Equal("threads OK: all counted calls came from the main thread", ThreadCount.Report()[0], "first line");
            Check.Equal("not called since the last time, so this says nothing about: " + Outline, ThreadCount.Report()[1], "nobody drew yet");

            game.Draw(0);
            game.Guard.SetEnabled(IdleOutline.Id, false);
            game.Guard.UpdateHooks();
            game.Draw(0);
            Check.Equal($"threads OK: all counted calls came from the main thread | {Outline} (idle-outline): 2 calls from the main thread, 0 from others; since the last time 2 and 0",
                string.Join(" | ", ThreadCount.Report()), "patch on and off");
            Check.True(ThreadCount.Report()[1].StartsWith("not called since the last time"), "only new calls count");

            // For the recordings, which the counters would slow down.
            Main.gameMenu = true;
            Main.menuMode = 10;
            Check.True(!ThreadCount.Set(false) && IsHooked(), "not while a world is loading");
            Main.menuMode = MenuID.Title;
            Check.True(ThreadCount.Set(false) && !IsHooked(), "out");
            game.Draw(0);
            Check.Equal($"threads OFF: nothing is counted until /stlab threads on | not called since the last time, so this says nothing about: {Outline}",
                string.Join(" | ", ThreadCount.Report().Take(2)), "nothing counted");
            Check.True(ThreadCount.Set(true) && ThreadCount.Set(true) && IsHooked(), "in again");
            game.Draw(0);
            Check.True(ThreadCount.Report()[1].EndsWith("3 calls from the main thread, 0 from others; since the last time 1 and 0"), "goes on, counted once");

            var thread = new Thread(() => game.Draw(0));
            thread.Start();
            thread.Join();
            var report = ThreadCount.Report();
            Check.Equal("threads STOP: other threads call " + Outline, report[0], "another thread");
            Check.True(report[1].EndsWith("3 calls from the main thread, 1 from others; since the last time 0 and 1"), report[1]);
            Check.True(report[2].Contains(nameof(IdleOutlineTests.OutlineGame.Draw)), "says who it was: " + report[2]);
            Check.True(ThreadCount.Report()[0].StartsWith("threads STOP"), "for the rest of the session");
            Check.True(!ThreadCount.Set(false) && IsHooked(), "and the counters stay where they are");
        }
        finally
        {
            ThreadCount.Remove();
            (Main.gameMenu, Main.menuMode) = before;
        }
        Check.True(!IsHooked(), "nothing left behind");

        // The patch is off here or uses an edit, so any plain hook is the counter.
        static bool IsHooked() => DetourManager.GetDetourInfo(typeof(TileEdgeHighlight).GetMethod("CombineTileTargets", BindingFlags.Instance | BindingFlags.NonPublic)).Detours.Any();
    }
}
