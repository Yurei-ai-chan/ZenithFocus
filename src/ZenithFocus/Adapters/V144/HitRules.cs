using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocus.Adapters.V144;

internal enum HitRule : byte
{
    /// <summary>The game does everything itself.</summary>
    Leave,

    /// <summary>Projectile.Colliding only compares the two rectangles.</summary>
    Rectangles,

    /// <summary>
    /// Mods have a test of their own, and it only reads. So it can be asked ahead of time; without an answer, the two
    /// rectangles decide.
    /// </summary>
    AskMods,

    /// <summary>The same, but the only test is one that rarely has an opinion: see <see cref="OptInTest"/>.</summary>
    OptIn,
}

/// <summary>Which projectiles and NPCs the hit filter may decide about.</summary>
[NoJIT]
internal sealed class HitRules(HitRule[] projectiles, Type[] projectileClasses, bool[] leftNpcs)
{
    // Projectile.Colliding has its own test for these. RealTargetTests compares both lists with the installed game.
    internal static readonly int[] SpecialTypes =
    [
        85, 455, 461, 464, 466, 537, 580, 598, 607, 611, 614, 623, 632, 636, 642, 661, 684, 686, 687, 697, 699, 707, 711, 756,
        758, 802, 842, 871, 872, 877, 878, 879, 919, 923, 927, 932, 933, 938, 939, 940, 941, 942, 943, 944, 945, 961, 963, 973,
        974, 985,
    ];

    internal static readonly int[] SpecialAiStyles = [15, 19, 137, 190];

    // The game makes this one's rectangle bigger before it tests.
    internal const int EnlargedNpc = NPCID.SolarCrawltipedeTail;

    /// <summary>
    /// ReadOnlyCheck flags these, but they were read to the end and only answer: all they ever write are first-time
    /// caches. With other code than the one that was read, the check decides. To renew them: see tests/GuardTests/Review.cs.
    /// </summary>
    internal static ReviewedMethod[] Reviewed =>
    [
        // InnoVault 1.9.107
        new("InnoVault", "InnoVault.Combat.NPCHurtbox", "CanBeHitByProjectile", "B1B866B3D31E89F798A4E1B04AA05ECB"),
        // CalamityOverhaul 0.9209. Some NPCs it changes through InnoVault ask Get for their numbers.
        new("CalamityOverhaul", "CalamityOverhaul.CWRID", "Get", "5E4CA54DD921CFBFBDDA5C62747108B0"),
        new("CalamityOverhaul", "CalamityOverhaul.Content.LegendWeapon.OnikiriLegend.Inscriptions.OniMeiActionContext", "CanHitNPC", "055FD3732223FA2579ED9826AF3BEED0"),
    ];

    /// <summary>Good for one Damage call, as long as type and aiStyle stay what they are.</summary>
    public HitRule For(Projectile projectile)
    {
        int type = projectile.type;
        bool left = (uint)type >= (uint)projectiles.Length
            // While a mod's projectile runs a vanilla AI, its type is that of the vanilla projectile.
            || projectile.ModProjectile?.GetType() != projectileClasses[type]
            || Array.IndexOf(SpecialAiStyles, projectile.aiStyle) >= 0
            || ProjectileID.Sets.IsAWhip[type];
        return left ? HitRule.Leave : projectiles[type];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)] // see HitFilter.Test
    public bool Leaves(NPC npc) => (uint)npc.type >= (uint)leftNpcs.Length || leftNpcs[npc.type];

    /// <summary>From now on the game does everything itself for this type.</summary>
    public void LeaveType(int type) => projectiles[type] = HitRule.Leave;

    public int Count(HitRule rule) => projectiles.Skip(1).Count(found => found == rule);

    /// <param name="testsOnlyRead">One entry for every mod test that applies to this type: whether it only reads.</param>
    internal static HitRule Decide(int type, IReadOnlyCollection<bool> testsOnlyRead)
    {
        if (SpecialTypes.Contains(type) || testsOnlyRead.Contains(false))
            return HitRule.Leave;
        return testsOnlyRead.Count > 0 ? HitRule.AskMods : HitRule.Rectangles;
    }

    // ---- Built once, after all mods have loaded ----

    /// <summary>
    /// Finds hooks that run for every projectile, NPC or player and do more than answer whether something can be hit.
    /// Skipping the question would skip that as well, so the filter cannot run with them.
    /// </summary>
    public static (Type Class, ModWork Work)[] FindSharedWork(ReadOnlyCheck check,
        IEnumerable<GlobalProjectile> globalProjectiles, IEnumerable<GlobalNPC> globalNpcs, IEnumerable<ModPlayer> players)
    {
        var questions = new List<(Type Class, MethodInfo Method)>();
        foreach (var global in globalProjectiles)
            questions.Add((global.GetType(), ((Func<Projectile, NPC, bool?>)global.CanHitNPC).Method));
        foreach (var global in globalNpcs)
            questions.Add((global.GetType(), ((Func<NPC, Projectile, bool?>)global.CanBeHitByProjectile).Method));
        foreach (var player in players)
        {
            questions.Add((player.GetType(), ((Func<NPC, bool>)player.CanHitNPC).Method));
            questions.Add((player.GetType(), ((Func<Projectile, NPC, bool?>)player.CanHitNPCWithProj).Method));
        }
        return questions.Select(question => (question.Class, Work: FindWork(check, question.Class, question.Method)))
            .Where(question => question.Work != null).ToArray();
    }

    /// <summary>
    /// What to tell the player about them. If all it takes is a new review, name the mods, otherwise the hooks that stay a problem.
    /// </summary>
    public static (PatchReason Reason, string Detail) Blame((Type Class, ModWork Work)[] shared)
    {
        var unknown = shared.Where(found => found.Work.ChangedMod == null).Select(found => found.Class.FullName).Distinct().ToArray();
        return unknown.Length > 0
            ? (PatchReason.ForeignSideEffect, string.Join(", ", unknown))
            : (PatchReason.UncheckedModVersion, string.Join(", ", shared.Select(found => found.Work.ChangedMod).Distinct()));
    }

    /// <param name="leftNpc">One more NPC type to leave to the game, or 0.</param>
    /// <param name="questions">Receives the classes left out because their own hit question does more than answer.</param>
    /// <param name="tests">The same for collision tests.</param>
    /// <param name="optIn">The global class with the <see cref="OptInTest"/>, if there is one.</param>
    public static HitRules Build(ReadOnlyCheck check, IEnumerable<GlobalProjectile> globalProjectiles, int leftNpc,
        List<(Type Class, ModWork Work)> questions, List<(Type Class, ModWork Work)> tests, GlobalProjectile optIn = null)
    {
        var globalTests = globalProjectiles
            .Select(global => (Global: global, Test: ((Func<Projectile, Rectangle, Rectangle, bool?>)global.Colliding).Method))
            .Where(found => IsOverride(found.Test))
            .ToDictionary(found => found.Global, found => OnlyReads(found.Global.GetType(), found.Test, tests));
        var projectiles = new HitRule[ProjectileLoader.ProjectileCount];
        var classes = new Type[projectiles.Length];
        for (int type = 1; type < projectiles.Length; type++)
        {
            var projectile = ProjectileLoader.GetProjectile(type);
            classes[type] = projectile?.GetType();
            if (projectile != null && !OnlyReads(classes[type], ((Func<NPC, bool?>)projectile.CanHitNPC).Method, questions))
                continue;
            var globals = GlobalTypeLookups<GlobalProjectile>.GetGlobalsForType(type).Where(globalTests.ContainsKey).ToArray();
            var testsOnlyRead = globals.Select(global => globalTests[global]).ToList();
            if (projectile != null && ((Func<Rectangle, Rectangle, bool?>)projectile.Colliding).Method is var ownTest && IsOverride(ownTest))
                testsOnlyRead.Add(OnlyReads(classes[type], ownTest, tests));
            projectiles[type] = Decide(type, testsOnlyRead);
            if (projectiles[type] == HitRule.AskMods && testsOnlyRead.Count == 1 && globals is [var only] && only == optIn)
                projectiles[type] = HitRule.OptIn;
        }

        var leftNpcs = new bool[NPCLoader.NPCCount];
        leftNpcs[EnlargedNpc] = leftNpcs[leftNpc] = true;
        for (int type = NPCID.Count; type < leftNpcs.Length; type++)
        {
            var npc = NPCLoader.GetNPC(type);
            leftNpcs[type] |= !OnlyReads(npc.GetType(), ((Func<Projectile, bool?>)npc.CanBeHitByProjectile).Method, questions);
        }
        return new HitRules(projectiles, classes, leftNpcs);

        bool OnlyReads(Type owner, MethodInfo method, List<(Type Class, ModWork Work)> others)
        {
            var found = FindWork(check, owner, method);
            if (found != null)
                others.Add((owner, found));
            return found == null;
        }
    }

    static ModWork FindWork(ReadOnlyCheck check, Type owner, MethodInfo method) =>
        IsOverride(method) ? check.FindWork(method, owner) : null;

    static bool IsOverride(MethodInfo method) => method != method.GetBaseDefinition();
}
