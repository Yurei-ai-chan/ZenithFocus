using System.Linq;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria.ModLoader;

namespace ZenithFocus;

internal sealed class StatusCommand : ModCommand
{
    public override string Command => "zenithfocus";

    public override CommandType Type => CommandType.Chat;

    public override string Usage => "/zenithfocus status | on <id> | off <id> | verify <id> on|off";

    public override string Description => Text("Status.Description");

    public override void Action(CommandCaller caller, string input, string[] args)
    {
        var mod = (ZenithFocusMod)Mod;
        bool known = args switch
        {
            ["status"] => true,
            [("on" or "off") and var verb, var id] => mod.Guard.SetEnabled(id, verb == "on"),
            ["verify", var id, "on" or "off"] => mod.Guard.GetStatus(id) != null,
            _ => false,
        };
        if (!known)
        {
            caller.Reply(Usage);
            return;
        }

        // Commands run right after PostUpdateInput, so this is as good a moment. The answer then shows the new state, unless
        // hooks cannot be moved right now: then the patch is only off by its flag, or waits.
        // After "off" there are no hooks, so this is the baseline to compare with. With Calamity, hit questions then cost
        // what they cost without ZenithFocus. Without any other edit of Projectile.Damage they stay about 10% slower: the
        // runtime compiled the original while it was hooked, without knowing how it is used, and does that only once.
        mod.Guard.UpdateHooks();
        if (args is ["verify", var patchId, var mode] && !mod.Guard.SetVerifying(patchId, mode == "on"))
            caller.Reply(Text("Status.CannotVerify", patchId));

        caller.Reply(Text("Status.Title", mod.Version));
        foreach (var status in mod.Guard.GetStatuses())
        {
            string state = Text("States." + status.State);
            caller.Reply(status.Reason == PatchReason.None
                ? Text("Status.Line", status.Id, state)
                : Text("Status.LineWithReason", status.Id, state, Text("Reasons." + status.Reason, status.Detail)));
            if (status.HooksStay)
                caller.Reply(Text("Status.HooksStay", status.Id));
        }
        if (mod.Guard.GetStatus(HitFilter.Id) is not { State: PatchState.NotInstalled })
            caller.Reply(Text("Status.HitFilterCounts", HitFilter.Counts));
        if (mod.Guard.GetStatus(HitJump.Id) is not { State: PatchState.NotInstalled })
            caller.Reply(Text("Status.HitJumpCounts", HitJump.Counts));
        if (HitFilter.LeftTypes.Count > 0)
            caller.Reply(Text("Status.HitFilterLeftTypes", HitFilter.Id, string.Join(", ", HitFilter.LeftTypes)));
        if (mod.Guard.GetStatus(SectionSpread.Id) is not { State: PatchState.NotInstalled })
        {
            caller.Reply(Text("Status.SectionSpreadCounts", SectionSpread.Finished, SectionSpread.LeftToGame,
                SectionSpread.TotalMs.ToString("0"), SectionSpread.LongestMs.ToString("0.0")));
        }
        if (mod.Guard.GetStatus(IdleOutline.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.IdleOutlineCounts", IdleOutline.Skipped, IdleOutline.Drawn));
        if (mod.Guard.GetStatus(ArenaCull.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.ArenaCullCounts", ArenaCull.Skipped, ArenaCull.Drawn));
        if (mod.Guard.GetStatus(ShadowScan.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.ShadowScanCounts", ShadowScan.Counts));
        if (mod.Guard.GetStatus(MusicScan.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.MusicScanCounts", MusicScan.Counts));
        if (mod.Guard.GetStatus(LumenylScan.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.LumenylScanCounts", LumenylScan.Skipped, LumenylScan.Searched));
        foreach (var first in new[] { TypeFirst.Goozma, TypeFirst.OldDuke })
        {
            if (first != null && mod.Guard.GetStatus(first.Id) is { State: not PatchState.NotInstalled })
                caller.Reply(Text("Status.TypeFirstCounts", first.Counts));
        }
        foreach (var once in new[] { LookupOnce.Boss, LookupOnce.Icon })
        {
            if (once != null && mod.Guard.GetStatus(once.Id) is { State: not PatchState.NotInstalled })
                caller.Reply(Text("Status.LookupOnceCounts", once.Counts));
        }
        if (mod.Guard.GetStatus(DashCooldowns.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.DashCooldownsCounts", DashCooldowns.Counts));
        if (mod.Guard.GetStatus(ColosseumCheck.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.ColosseumCheckCounts", ColosseumCheck.Counts));
        if (mod.Guard.GetStatus(EntropyShots.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.EntropyShotsCounts", EntropyShots.Counts));
        if (mod.Guard.GetStatus(SegmentSprites.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.SegmentSpritesCounts", SegmentSprites.Counts));
        if (mod.Guard.GetStatus(ClearRain.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.ClearRainCounts", ClearRain.Counts));
        if (mod.Guard.GetStatus(NoBuffs.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.NoBuffsCounts", NoBuffs.Counts));
        if (mod.Guard.GetStatuses().Any(status => status.Id.StartsWith(FightFirst.Id) && status.State != PatchState.NotInstalled))
        {
            var (world, calamity) = LaterGrowth.Debts;
            var (music, quests) = FewerChecks.Counts;
            caller.Reply(Text("Status.FightFirstNow", Text("Status.FightFirst" + FightFirst.Now), (world / 60).ToString("0"), (calamity / 60).ToString("0")));
            caller.Reply(Text("Status.FightFirstCounts", LaterGrowth.PutOff, music, quests));
        }
        if (mod.Guard.GetStatus(HiddenPlayer.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.HiddenPlayerCounts", HiddenPlayer.Skipped, HiddenPlayer.Drawn));
        if (mod.Guard.GetStatus(HiddenPlayerHunt.Id) is { State: not PatchState.NotInstalled })
            caller.Reply(Text("Status.HiddenPlayerHuntCounts", HiddenPlayerHunt.Skipped, HiddenPlayerHunt.Drawn));
        foreach (var (id, verifying) in new[] { (HitFilter.Id, HitFilter.Verifying), (ShadowScan.Id, ShadowScan.Verifying), (MusicScan.Id, MusicScan.Verifying),
            (TypeFirst.GoozmaId, TypeFirst.Goozma is { Verifying: true }), (TypeFirst.OldDukeId, TypeFirst.OldDuke is { Verifying: true }),
            (LookupOnce.BossId, LookupOnce.Boss is { Verifying: true }), (LookupOnce.IconId, LookupOnce.Icon is { Verifying: true }), (DashCooldowns.Id, DashCooldowns.Verifying),
            (ColosseumCheck.Id, ColosseumCheck.Verifying), (EntropyShots.Id, EntropyShots.Verifying),
            (NoBuffs.Id, NoBuffs.Verifying) })
        {
            if (verifying)
                caller.Reply(Text("Status.Verifying", id));
        }
        if (SectionSpread.BlockedByNoxusBoss)
            caller.Reply(Text("Status.BlockedByNoxusBoss", SectionSpread.Id));
        if (mod.Api.ExcludedAiStyleCount > 0)
            caller.Reply(Text("Status.ExcludedAiStyles", mod.Api.ExcludedAiStyleCount));
    }

    string Text(string key, params object[] args) => Mod.GetLocalization(key).Format(args);
}
