using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.Utilities;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// Projectile.Damage asks every mod whether the projectile can hit an NPC, and only then whether the two touch at all.
/// If they do not touch, the answers make no difference. The filter tests that first and skips the question.
/// </summary>
/// <remarks>
/// The hot path is <see cref="CanHitNpc"/>: up to 17,000 calls per game update. That is why the question itself has no
/// hook, which costs more than the filter's whole test. The one place that asks it is changed instead. The running call
/// is only tracked on the main thread.
/// </remarks>
[NoJIT]
internal static class HitFilter
{
    public const string Id = "hit-filter";

    /// <summary>What we know about the Damage call that is running.</summary>
    internal struct Call
    {
        /// <summary>Null when this Damage call is left to the game.</summary>
        public Projectile Projectile;

        /// <summary>Leave until the game has worked out the hitbox.</summary>
        public HitRule Rule;
        public Rectangle Hitbox;
        public int Type;
        public int AiStyle;

        /// <summary>The game goes through the NPCs in order, so an index below this is not its own question.</summary>
        public int NextNpc;

        /// <summary><see cref="State.TimesOff"/> when this call began.</summary>
        public int TimesOff;

        // Verify mode: what the next call to Projectile.Colliding should look like, if there is one.
        public NPC Expected;
        public Rectangle ExpectedTarget;
        public bool ExpectedToTouch;

        /// <summary>
        /// What Damage works out before its loop and keeps to the end, see <see cref="HitJump.LoopStarts"/>. No array when
        /// there was no jump by then.
        /// </summary>
        public int[] Immunity;
        public bool MeleeCooldown;

        /// <summary>Verify mode: a jump would have left out the NPCs up to right before this one.</summary>
        public int ApartUntil;

        /// <summary>Verify mode: the slot behind the last question.</summary>
        public int Compared;
    }

    /// <summary>
    /// Everything the hooks read and write. In one object, because a mod can be unloaded, and that makes every method
    /// that uses static fields look them up first: about 5 ns each time.
    /// </summary>
    internal sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;
        public volatile bool Jumping;

        /// <summary>
        /// Lets a Damage call notice that the patch was off in between, even if it is on again: it missed something.
        /// </summary>
        public int TimesOff;
        public Call Call;
        public HitRules Rules;

        // See OptInTest.
        public volatile bool OptInWatched;
        public Type OptInClass;
        public int OptInIndex = -1;
        public Func<GlobalProjectile, bool> HasOptedOut;

        /// <summary>Projectile types that were left to the game because a test threw, for the status.</summary>
        public readonly List<string> LeftTypes = [];

        public long Asked, Skipped, Abandoned, Verified, RectanglesVerified, Mismatched;
        public long Jumps, JumpedOver, JumpsVerified, JumpsMismatched;

        public void SetActive(bool active)
        {
            // Counted first: whoever sees the patch on again then also sees that it was off.
            if (!active)
                TimesOff++;
            Active = active;
        }

        /// <summary>
        /// Whether nobody but the two rectangles decides about the projectile of the running call. Good until the next code
        /// of a mod runs.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)] // see Test
        public bool OnlyRectangles(Projectile projectile) =>
            Call.Rule == HitRule.Rectangles || Call.Rule == HitRule.OptIn && OptInTest.HasNoOpinion(this, projectile);

        /// <summary>The rest of the running Damage call is left to the game. Calls around it are not affected.</summary>
        public void Abandon()
        {
            Call.Projectile = null;
            Abandoned++;
        }
    }

    enum Contact : byte
    {
        /// <summary>The game has to find out.</summary>
        Unknown,
        Touching,
        Apart,
    }

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string DamageIl = "1BACDCD1BC7438C83F8753160230C6DC";
    const string GetHitboxIl = "B9717A298374DBEBADEE312810F284E6";
    const string CanHitNpcIl = "A9B2FE762944C62C90D85581BCC38B3D";
    const string CollidingIl = "2A3C3F044277122277147750BB8BE3AB";
    const string LoaderCollidingIl = "5E91DA3803EA2C74865C6D8ACC4D3D94";
    const string GetRectIl = "6F87F11B9C3D7FE1AA770EB9D8C9151F";

    // No initializer: it would add a static constructor check to every call.
    internal static State _state;

    static PatchManager _guard;
    static Patch _patch;
    static Dependency _getRect;
    static Action<string> _info;

    /// <summary>In the order of the text Status.HitFilterCounts.</summary>
    public static object[] Counts =>
    [
        _state.Asked, _state.Skipped, _state.Abandoned, _state.Verified, _state.RectanglesVerified, _state.Mismatched,
    ];

    public static bool Verifying => _state.Verifying;

    public static IReadOnlyList<string> LeftTypes => _state.LeftTypes;

    internal static HitRules Rules
    {
        set => _state.Rules = value;
    }

    public static Patch Create(PatchManager guard, Action<string> info)
    {
        var damage = new MethodSpec(typeof(Projectile), "Damage", false, typeof(void));
        var question = new MethodSpec(typeof(CombinedHooks), "CanHitNPCWithProj", true, typeof(bool?), typeof(Projectile), typeof(NPC));
        var getHitbox = new MethodSpec(typeof(Projectile), "Damage_GetHitbox", false, typeof(Rectangle));
        var colliding = new MethodSpec(typeof(Projectile), "Colliding", false, typeof(bool), typeof(Rectangle), typeof(Rectangle));

        var state = _state = new State();
        _guard = guard;
        _info = info;
        _getRect = new Dependency(new MethodSpec(typeof(NPC), "getRect", false, typeof(Rectangle)), GetRectIl)
        {
            // Changes the rectangle of AvatarOfEmptiness only, an NPC the filter leaves alone. See BuildRules.
            AllowedHooks =
            [
                // NoxusBoss 1.2.31
                new("NoxusBoss", "NoxusBoss.Content.NPCs.Bosses.Avatar.SecondPhaseForm.AvatarOfEmptiness", "FixHurtbox", "BEE62D282A893C921268F891974E88B1"),
            ],
        };
        var redirect = new CallRedirect(damage, question, ((Func<Projectile, NPC, bool?>)CanHitNpc).Method, DamageIl)
        {
            // Both only change damage and critical hits, after something was hit.
            AllowedEdits =
            [
                // CalamityMod 2.2.4
                new("CalamityMod", "CalamityMod.ILEditing.ILChanges", "PreventVanillaWhipTagCrits", "454B7FA5F0C5B121ABD00C09DAD9420C"),
                new("CalamityMod", "CalamityMod.ILEditing.ILChanges", "VanillaBossResistChanges", "B6371E00075BCE85D691AAE4A64D05AC"),
            ],
        };
        _patch = new Patch(Id, [redirect], state.SetActive)
        {
            Wraps =
            [
                new Wrap(getHitbox, ((Func<Func<Projectile, Rectangle>, Projectile, Rectangle>)GetHitbox).Method, GetHitboxIl),
                new Wrap(damage, ((Action<Action<Projectile>, Projectile>)Damage).Method, DamageIl),
            ],
            Dependencies =
            [
                new Dependency(question, CanHitNpcIl),
                new Dependency(getHitbox, GetHitboxIl),
                new Dependency(colliding, CollidingIl)
                {
                    // Changes the test for whips only, which the filter leaves alone.
                    AllowedHooks =
                    [
                        // FancyWhips 1.1
                        new("FancyWhips", "FancyWhips.FancyWhipsSystem", "OnProjectileColliding", "8743FFDA2399E50EEB13D0A68C771C04"),
                        // Our own measuring tool. It only counts.
                        ReviewedMethod.OwnTool("ZenithFocusLab", "CountColliding"),
                    ],
                },
                new Dependency(new MethodSpec(typeof(ProjectileLoader), "Colliding", true, typeof(bool?),
                    typeof(Projectile), typeof(Rectangle), typeof(Rectangle)), LoaderCollidingIl),
                _getRect,
            ],
            VerifyWraps =
            [
                new Wrap(colliding, ((Func<Func<Projectile, Rectangle, Rectangle, bool>, Projectile, Rectangle, Rectangle, bool>)Colliding).Method,
                    CollidingIl),
            ],
            SetVerifying = verifying => state.Verifying = verifying,
            ConflictingMods = ["tOptimization"], // has a projectile filter of its own
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
        _getRect = null;
        _info = null;
    }

    /// <summary>Works out what may be filtered. Call after every mod has finished its setup, before the patch can run.</summary>
    public static void BuildRules()
    {
        if (_guard.GetStatus(Id) is not { State: PatchState.Standby })
            return;
        try
        {
            var clock = Stopwatch.StartNew();
            if (!ModContent.TryFind<ModNPC>("NoxusBoss", "AvatarOfEmptiness", out var avatar))
                _getRect.AllowedHooks = [];

            var modTypes = ModLoader.Mods.Where(mod => mod.Code != typeof(Mod).Assembly)
                .SelectMany(mod => AssemblyManager.GetLoadableTypes(mod.Code)).ToArray();
            var globalProjectiles = ModContent.GetContent<GlobalProjectile>();
            var shared = HitRules.FindSharedWork(new ReadOnlyCheck(typeof(UnifiedRandom), modTypes, HitRules.Reviewed), globalProjectiles,
                ModContent.GetContent<GlobalNPC>(), ModContent.GetContent<ModPlayer>());
            if (shared.Length > 0)
            {
                _info($"{Id}: found in the hit questions of other mods: {Describe(shared)}");
                var (reason, detail) = HitRules.Blame(shared);
                _guard.TurnOff(_patch, reason, detail);
                return;
            }

            // Without the reviews: for a single type it is good enough to leave it to the game.
            var check = new ReadOnlyCheck(typeof(UnifiedRandom), modTypes);
            var questions = new List<(Type Class, ModWork Work)>();
            var tests = new List<(Type Class, ModWork Work)>();
            var rules = _state.Rules = HitRules.Build(check, globalProjectiles, avatar?.Type ?? 0, questions, tests,
                OptInTest.Find(_state, globalProjectiles));
            _info($"{Id}: rules built in {clock.ElapsedMilliseconds} ms. Projectile types tested by rectangle: "
                + $"{rules.Count(HitRule.Rectangles)}, by rectangle while a mod has no opinion: {rules.Count(HitRule.OptIn)}, "
                + $"by asking mods: {rules.Count(HitRule.AskMods)}, left to the game: {rules.Count(HitRule.Leave)}.");
            _info($"{Id}: hit questions that do more than answer: {questions.Count}. {Describe(questions)}");
            // Hundreds in big mods, so only the number for each mod.
            _info($"{Id}: collision tests that do more than answer: {tests.Count}. "
                + string.Join(", ", tests.GroupBy(found => found.Class.Assembly.GetName().Name).Select(mod => $"{mod.Key} {mod.Count()}")));
        }
        catch (Exception e)
        {
            _guard.TurnOff(_patch, PatchReason.CheckFailed, e.GetType().Name);
        }

        static string Describe(IEnumerable<(Type Class, ModWork Work)> found) =>
            string.Join("; ", found.Select(found => $"{found.Class.FullName}: {found.Work.What}"));
    }

    // ---- The hooks ----

    internal static void Damage(Action<Projectile> original, Projectile projectile)
    {
        // In single player the game never does this on another thread. If a mod does, its calls must not mix with the
        // game's. Once per call is enough: everything else this patch hooks runs inside of it.
        if (!Program.IsMainThread)
        {
            _guard.KeepHooks(_patch);
            original(projectile);
            return;
        }

        var state = _state;
        // Hits can cause more Damage calls, even of the same projectile, so every call gets its own state.
        bool active = state.Active;
        var outer = state.Call;
        state.Call = default;
        if (active)
            (state.Call.Projectile, state.Call.TimesOff) = (projectile, state.TimesOff);
        try
        {
            original(projectile);
        }
        catch (Exception e) when (active && _guard.ReportException(_patch, e))
        {
            // Never entered: the filter returns false.
        }
        finally
        {
            state.Call = outer;
        }
    }

    internal static Rectangle GetHitbox(Func<Projectile, Rectangle> original, Projectile projectile)
    {
        var hitbox = original(projectile);
        var state = _state;
        ref var call = ref state.Call;
        if (!ReferenceEquals(projectile, call.Projectile))
            return hitbox;

        if (call.NextNpc > 0)
        {
            // Damage only does this before its loop. Either a mod wants the hitbox for itself, or it runs Damage a
            // second time inside our hook. Nobody can say which one, so do not trust the hitbox we have any longer.
            state.Abandon();
            return hitbox;
        }
        call.Rule = state.Rules.For(projectile);
        if (call.Rule == HitRule.Leave)
            call.Projectile = null;
        call.Hitbox = hitbox;
        call.Type = projectile.type;
        call.AiStyle = projectile.aiStyle;
        return hitbox;
    }

    /// <summary>
    /// Damage calls this instead of CombinedHooks.CanHitNPCWithProj. When the two do not touch, nobody needs to be asked.
    /// </summary>
    internal static bool? CanHitNpc(Projectile projectile, NPC npc)
    {
        var state = _state;
        if (state.Active)
        {
            if (state.Verifying)
                return VerifiedCanHitNpc(state, projectile, npc);
            if (Test(state, projectile, npc, out _) == Contact.Apart)
            {
                state.Skipped++;
                return false;
            }
        }
        return CombinedHooks.CanHitNPCWithProj(projectile, npc);
    }

    // The runtime compiles the code of mods only once and inlines little on its own. This is worth 10 ns.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Contact Test(State state, Projectile projectile, NPC npc, out Rectangle target)
    {
        state.Asked++;
        target = default;
        ref var call = ref state.Call;
        if (!ReferenceEquals(projectile, call.Projectile) || call.Rule == HitRule.Leave || call.TimesOff != state.TimesOff)
            return Contact.Unknown;

        call.Expected = null;
        int index = npc.whoAmI;
        if (index < call.NextNpc)
        {
            state.Abandon();
            return Contact.Unknown;
        }
        call.NextNpc = index + 1;
        if (projectile.type != call.Type || projectile.aiStyle != call.AiStyle || state.Rules.Leaves(npc)
            || GameMoves(npc))
        {
            return Contact.Unknown;
        }

        target = RectangleOf(npc);
        // What Projectile.Colliding does with every projectile the rules let through, minus its long list of vanilla types.
        if (!state.OnlyRectangles(projectile))
            return AskMods(state, projectile, target);
        return call.Hitbox.Intersects(target) ? Contact.Touching : Contact.Apart;
    }

    /// <summary>
    /// For its own test the game adds netOffset to the position and takes it away again. That can change the last bit, and
    /// it turns a position of -0 into 0. So these NPCs are left to the game. Bosses of some mods shake this way.
    /// </summary>
    /// <remarks>An offset of -0 or NaN counts as one. Reading both numbers of a vector at once saves 0.4 ns per NPC.</remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool GameMoves(NPC npc)
    {
        const uint MinusZero = 0x80000000;
        ulong offset = Unsafe.As<Vector2, ulong>(ref npc.netOffset), position = Unsafe.As<Vector2, ulong>(ref npc.position);
        return offset != 0 || (uint)position == MinusZero || position >> 32 == MinusZero;
    }

    /// <summary>What NPC.getRect returns inside the loop for an NPC the game does not move.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Rectangle RectangleOf(NPC npc) => new((int)npc.position.X, (int)npc.position.Y, npc.width, npc.height);

    static Contact AskMods(State state, Projectile projectile, Rectangle target)
    {
        var hitbox = state.Call.Hitbox;
        try
        {
            return ProjectileLoader.Colliding(projectile, hitbox, target) ?? hitbox.Intersects(target) ? Contact.Touching : Contact.Apart;
        }
        catch (Exception e)
        {
            LeaveType(state, projectile, e);
            return Contact.Unknown;
        }
    }

    /// <summary>
    /// For a mod's test that threw when it was asked ahead of time. The game might not have come to it, so nobody else hears
    /// of the exception. If it does come to it, it runs into the exception by itself. From then on the game does everything
    /// for this type: the test may well throw again, and catching that takes longer than anything we save.
    /// </summary>
    internal static void LeaveType(State state, Projectile projectile, Exception e)
    {
        state.Rules.LeaveType(projectile.type);
        state.Abandon();
        string what = $"{projectile.ModProjectile?.FullName ?? "vanilla type " + projectile.type} ({e.GetType().Name})";
        state.LeftTypes.Add(what);
        _info($"{Id}: a collision test threw, so this projectile type is left to the game: {what}");
    }

    // ---- Verify mode ----

    static bool? VerifiedCanHitNpc(State state, Projectile projectile, NPC npc)
    {
        var contact = Test(state, projectile, npc, out var target);
        if (contact == Contact.Apart)
        {
            state.Verified++;
            if (projectile.Colliding(state.Call.Hitbox, target))
                ReportMismatch(projectile, npc, "they touch");
        }
        if (state.Jumping)
            HitJump.Verify(state, projectile, npc, contact == Contact.Apart);
        var answer = CombinedHooks.CanHitNPCWithProj(projectile, npc);
        if (state.Jumping && contact != Contact.Apart && answer == false)
            HitJump.Predict(state, projectile, npc.whoAmI);
        // From here to its collision test the game runs no mod's code, so the next test is about this NPC. There is
        // none when the answer is no, or when the two are on the same side.
        if (contact != Contact.Unknown && answer != false && ReferenceEquals(projectile, state.Call.Projectile))
        {
            state.Call.Expected = npc;
            state.Call.ExpectedTarget = target;
            state.Call.ExpectedToTouch = contact == Contact.Touching;
        }
        return answer;
    }

    /// <summary>Only in place during verify mode.</summary>
    internal static bool Colliding(
        Func<Projectile, Rectangle, Rectangle, bool> original, Projectile projectile, Rectangle hitbox, Rectangle target)
    {
        // Not only Damage calls this.
        if (!Program.IsMainThread)
        {
            _guard.KeepHooks(_patch);
            return original(projectile, hitbox, target);
        }

        var state = _state;
        if (!state.Active || state.Call.Expected is not { } npc || !ReferenceEquals(projectile, state.Call.Projectile))
            return original(projectile, hitbox, target);

        var expected = state.Call;
        state.Call.Expected = null;
        bool touches = original(projectile, hitbox, target);
        if (hitbox == expected.Hitbox && target == expected.ExpectedTarget)
        {
            state.RectanglesVerified++;
            if (touches != expected.ExpectedToTouch)
                ReportMismatch(projectile, npc, touches ? "the game says they touch" : "the game says they do not touch");
        }
        // After the NPCs, Damage uses the same method to test the player.
        else if (target != Main.LocalPlayer.getRect())
        {
            ReportMismatch(projectile, npc, $"the game compares {hitbox} and {target}, not {expected.Hitbox} and {expected.ExpectedTarget}");
        }
        return touches;
    }

    static void ReportMismatch(Projectile projectile, NPC npc, string what)
    {
        _state.Mismatched++;
        _guard.TurnOff(_patch, PatchReason.CheckFailed, Describe(projectile, npc, what));
    }

    internal static string Describe(Projectile projectile, NPC npc, string what) =>
        $"projectile {projectile.type} ({projectile.ModProjectile?.GetType().Name ?? "vanilla"}), "
        + $"NPC {npc.type} ({npc.ModNPC?.GetType().Name ?? "vanilla"}): {what}";
}
