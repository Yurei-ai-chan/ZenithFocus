using System;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// Most projectiles touch nothing, but Projectile.Damage still asks about every NPC, and only getting to
/// <see cref="HitFilter"/> and back costs more than its test. So whenever the answer was no, this tests the NPCs that follow
/// in one go and moves the loop's index to the last one that is apart. The game goes on with the first one that may matter.
/// </summary>
/// <remarks>
/// Between two questions the loop runs no mod's code and only reads. So nothing can change between this test and the
/// questions it stands for, and the NPCs behind the current one do not matter. The result is used up on the spot and never
/// kept, which makes it newer than any code that could have changed something.
/// <para>Where mods have a test of their own, it is asked about the same NPCs in the same order as without the jump. Only the
/// last one of a stretch, where the game goes on, is asked about twice.</para>
/// <para>The change to Damage is part of the hit filter's edit and comes and goes with it. Switching only the jump is a flag.
/// Without the filter it does nothing.</para>
/// <para>In the hit filter's verify mode nothing is jumped over. The stretch is remembered instead, and each question inside
/// it is compared with the game's own test. There the mods answer those questions, so unlike a jump a stretch does get older
/// than their code. A mod whose answers change NPCs shows up as a mismatch; <see cref="HitRules"/> should have found it.</para>
/// <para>What verify mode cannot cover is the last step, the store to the loop's index, and with it that the game really goes
/// on with the right NPC. RealHitTests in tests/GuardTests covers it: they compare whole Damage calls, hits included, with the
/// untouched method.</para>
/// </remarks>
[NoJIT]
internal static class HitJump
{
    public const string Id = "hit-jump";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string IsImmuneToTypeIl = "64EB2BD97DFBF764E5C5FB5871047B4E";
    const string CanHitWithMeleeIl = "130F26FFE5F0EC9ADB6B9929B1D2BBF9";
    const string FindDragonHeadIl = "FFC92703992B3B15A91C3328BD18BF89";

    static PatchManager _guard;
    static Patch _patch;

    /// <summary>In the order of the text Status.HitJumpCounts.</summary>
    public static object[] Counts =>
    [
        HitFilter._state.Jumps, HitFilter._state.JumpedOver, HitFilter._state.JumpsVerified, HitFilter._state.JumpsMismatched,
    ];

    /// <summary>Register it before the hit filter, whose edit asks whether there is a jump and may refuse it.</summary>
    public static Patch Create(PatchManager guard, Patch hitFilter)
    {
        var state = HitFilter._state;
        _guard = guard;
        hitFilter.Redirects[0].Jump = new LoopJump(((Func<Projectile, bool>)LoopStarts).Method, ((Func<Projectile, bool?, int, int>)NextSlot).Method,
            typeof(Main).GetField(nameof(Main.npc)), Main.maxNPCs,
            isWanted: () => guard.GetStatus(Id) is { State: PatchState.Standby or PatchState.Active },
            refused: () => guard.TurnOff(_patch, PatchReason.EditSiteNotUnique, "Projectile.Damage"))
        {
            // Read again for this: both only touch code that runs after a hit. They add nothing between the start of the loop
            // and the question, and need no NPC that was not hit.
            AllowedEdits =
            [
                // CalamityMod 2.2.4
                new("CalamityMod", "CalamityMod.ILEditing.ILChanges", "PreventVanillaWhipTagCrits", "454B7FA5F0C5B121ABD00C09DAD9420C"),
                new("CalamityMod", "CalamityMod.ILEditing.ILChanges", "VanillaBossResistChanges", "B6371E00075BCE85D691AAE4A64D05AC"),
            ],
        };
        _patch = new Patch(Id, [], jumping => state.Jumping = jumping)
        {
            Dependencies =
            [
                // What the loop calls before the question. Both only read, so nobody misses the calls that are left out.
                new Dependency(new MethodSpec(typeof(Projectile), "IsNPCIndexImmuneToProjectileType", true, typeof(bool), typeof(int), typeof(int)),
                    IsImmuneToTypeIl),
                new Dependency(new MethodSpec(typeof(Player), "CanHitNPCWithMeleeHit", false, typeof(bool), typeof(int)), CanHitWithMeleeIl),
                // And right before the loop. Only reads as well, and is called once more for the same answer.
                new Dependency(new MethodSpec(typeof(Projectile), "FindStardustDragonHeadOfOwner", false, typeof(Projectile)), FindDragonHeadIl),
            ],
        };
        return _patch;
    }

    public static void Clear()
    {
        _guard = null;
        _patch = null;
    }

    /// <summary>
    /// Damage asks this right before its loop. For a projectile the game handles alone the answer is no, and the jump costs
    /// nothing after that.
    /// </summary>
    internal static bool LoopStarts(Projectile projectile)
    {
        var state = HitFilter._state;
        ref var call = ref state.Call;
        if (!state.Jumping || !ReferenceEquals(projectile, call.Projectile))
            return false;
        // The segments of the stardust dragon share the immunity of its head.
        var head = projectile.type is >= 626 and <= 628 ? FindDragonHead(projectile) : null;
        call.Immunity = (head ?? projectile).localNPCImmunity;
        call.MeleeCooldown = projectile.usesOwnerMeleeHitCD && !projectile.npcProj && !projectile.trap && projectile.owner < 255;
        return true;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "FindStardustDragonHeadOfOwner")]
    static extern Projectile FindDragonHead(Projectile projectile);

    /// <summary>Damage calls this after every question. The loop goes on behind the slot that comes back.</summary>
    internal static int NextSlot(Projectile projectile, bool? answer, int slot)
    {
        // After any other answer the game goes on with this NPC.
        if (answer != false)
            return slot;
        var state = HitFilter._state;
        if (!state.Jumping || state.Verifying || !MayJump(state, projectile, slot))
            return slot;

        int end = state.OnlyRectangles(projectile)
            ? EndOfStretch(state, slot + 1, out int apart) : EndOfAskedStretch(state, projectile, slot + 1, out apart);
        if (apart > 0)
        {
            state.Jumps++;
            state.JumpedOver += apart;
        }
        return end - 1;
    }

    /// <summary>Whether the question about this slot was the game's own, and the filter may decide about the next ones.</summary>
    static bool MayJump(HitFilter.State state, Projectile projectile, int slot)
    {
        ref var call = ref state.Call;
        return ReferenceEquals(projectile, call.Projectile) && call.TimesOff == state.TimesOff
            && call.NextNpc == slot + 1 && projectile.type == call.Type && projectile.aiStyle == call.AiStyle;
    }

    /// <summary>The first slot from here on that the filter would not skip.</summary>
    static int EndOfStretch(HitFilter.State state, int slot, out int apart)
    {
        var npcs = Main.npc;
        var rules = state.Rules;
        var hitbox = state.Call.Hitbox;
        apart = 0;
        for (; slot < Main.maxNPCs; slot++)
        {
            var npc = npcs[slot];
            if (!npc.active)
                continue;
            if (npc.whoAmI != slot || rules.Leaves(npc) || HitFilter.GameMoves(npc) || hitbox.Intersects(HitFilter.RectangleOf(npc)))
                break;
            apart++;
        }
        return slot;
    }

    /// <summary>
    /// The same when mods have a test of their own. If one throws, there is no jump. The game goes on alone from here, and runs
    /// into the exception by itself if it comes to that test.
    /// </summary>
    static int EndOfAskedStretch(HitFilter.State state, Projectile projectile, int slot, out int apart)
    {
        try
        {
            var npcs = Main.npc;
            var rules = state.Rules;
            var hitbox = state.Call.Hitbox;
            int end = slot, found = 0;
            for (; end < Main.maxNPCs; end++)
            {
                var npc = npcs[end];
                if (!npc.active || PassesOver(ref state.Call, projectile, npc, end))
                    continue;
                if (npc.whoAmI != end || rules.Leaves(npc) || HitFilter.GameMoves(npc))
                    break;
                var target = HitFilter.RectangleOf(npc);
                if (ProjectileLoader.Colliding(projectile, hitbox, target) ?? hitbox.Intersects(target))
                    break;
                found++;
            }
            apart = found;
            return end;
        }
        catch (Exception e)
        {
            HitFilter.LeaveType(state, projectile, e);
            apart = 0;
            return slot;
        }
    }

    /// <summary>
    /// Whether the loop in Damage goes past this active NPC without a question. Nobody asks the mods about such an NPC, so
    /// the jump does not either. AskedJumpTests compares every condition with the loop itself.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)] // see HitFilter.Test
    static bool PassesOver(ref HitFilter.Call call, Projectile projectile, NPC npc, int slot)
    {
        if (npc.dontTakeDamage && !NPCID.Sets.ZappingJellyfish[npc.type] || npc.aiStyle == NPCAIStyleID.Fairy && npc.ai[2] > 1f)
            return true;
        bool alone = projectile.usesLocalNPCImmunity, byType = projectile.usesIDStaticNPCImmunity;
        if ((alone || byType) && !(alone && call.Immunity[slot] == 0)
            // Its name says the opposite of its answer.
            && !(byType && Projectile.IsNPCIndexImmuneToProjectileType(projectile.type, slot)))
        {
            return true;
        }
        return call.MeleeCooldown && !Main.player[projectile.owner].CanHitNPCWithMeleeHit(slot);
    }

    // ---- Verify mode ----

    /// <summary>
    /// Compares this question with what a jump would have done: that the game asks about the same NPCs, and that it would
    /// not have left out one that matters. Then it works out the next jump when there would be one.
    /// </summary>
    internal static void Verify(HitFilter.State state, Projectile projectile, NPC npc, bool apart)
    {
        ref var call = ref state.Call;
        if (!ReferenceEquals(projectile, call.Projectile) || call.Immunity == null)
            return;
        int slot = npc.whoAmI;
        if ((uint)slot >= Main.maxNPCs || !ReferenceEquals(npc, Main.npc[slot]))
        {
            // Nobody knows any more where the loop is.
            state.Abandon();
            return;
        }

        // Since the last question the loop has only read, so it saw the NPCs in between as they are now.
        for (int i = call.Compared; i < slot; i++)
        {
            if (Main.npc[i].active && !PassesOver(ref call, projectile, Main.npc[i], i))
                Report(Main.npc[i], "the game passes over it");
        }
        call.Compared = slot + 1;
        if (PassesOver(ref call, projectile, npc, slot))
            Report(npc, "the game does not pass over it");

        if (slot < call.ApartUntil)
        {
            state.JumpsVerified++;
            if (HitFilter.GameMoves(npc) || projectile.Colliding(call.Hitbox, HitFilter.RectangleOf(npc)))
                Report(npc, "a jump would have left it out");
        }
        else if (apart)
        {
            Predict(state, projectile, slot);
        }

        void Report(NPC npc, string what)
        {
            state.JumpsMismatched++;
            _guard.TurnOff(_patch, PatchReason.CheckFailed, HitFilter.Describe(projectile, npc, what));
        }
    }

    internal static void Predict(HitFilter.State state, Projectile projectile, int slot)
    {
        if (state.Call.Immunity == null || !MayJump(state, projectile, slot))
            return;
        // As the jump does it, mods included.
        int end = state.OnlyRectangles(projectile)
            ? EndOfStretch(state, slot + 1, out _) : EndOfAskedStretch(state, projectile, slot + 1, out _);
        state.Call.ApartUntil = end;
    }
}
