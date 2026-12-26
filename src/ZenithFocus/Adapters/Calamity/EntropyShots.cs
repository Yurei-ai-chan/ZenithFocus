using System;
using System.Reflection;
using ZenithFocus.Guard;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Before every projectile moves, CalamityEntropy goes through all 255 player slots to see whether it hits a player's Welking
/// Shield. This skips it for projectiles that cannot hurt a player: then each turn only goes on to the next player. For the
/// others it goes through the slots up to the last player, and asks the same question about each, if nobody has a shield.
/// </summary>
/// <remarks>
/// Whether the projectile touches the player is still asked, because other mods can answer that and do something.
/// The last player is looked up once per update. Nothing in the game or in the mods that were read adds a player between two
/// projectiles, except this computer's own one, which always counts.
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class EntropyShots
{
    public const string Id = "entropy-shots";

    sealed class State
    {
        public volatile bool Active;
        public volatile bool Verifying;

        /// <summary>Verify mode wants the original to do everything.</summary>
        public bool Whole;

        public Func<int> ShieldType;
        public Func<Vector2, float, float, Rectangle> Around;

        public uint LookedUp;
        public int LastPlayer = -1;

        public long Harmless, Short, Full, Verified, Mismatched;
    }

    // CalamityEntropy 4.3
    const string SearchIl = "B37EDD97E3D6BA02E54094A0A2F3332B";
    const string AroundIl = "2A2E14BF5D802C76143EA2B029F1344C";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string ActivePlayersIl = "5D5D7DEAD8795402E370F8050B86ED18";
    const string MoveNextIl = "67AB0A38A42CF28D670F250770D64E04";

    /// <summary>Of the space around a player in which the shield works, as written in the search.</summary>
    const float Size = 136f;

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Projectiles nobody had to go through all players for.</summary>
    public static long Skipped => _state == null ? 0 : _state.Harmless + _state.Short;

    /// <summary>In the order of the text Status.EntropyShotsCounts.</summary>
    public static object[] Counts => [_state.Harmless, _state.Short, _state.Full, _state.Verified, _state.Mismatched];

    public static bool Verifying => _state is { Verifying: true };

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf)
    {
        if (codeOf("CalamityEntropy") is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        var shield = code.GetType("CalamityEntropy.Content.Projectiles.WelkingShield");
        var tools = code.GetType("CalamityEntropy.CEUtils");
        var around = tools?.GetMethod("getRectCentered", Static, [typeof(Vector2), typeof(float), typeof(float)]);
        bool found = around?.ReturnType == typeof(Rectangle) && shield?.IsSubclassOf(typeof(ModProjectile)) == true;
        if (found)
        {
            state.Around = around.CreateDelegate<Func<Vector2, float, float, Rectangle>>();
            state.ShieldType = typeof(ModContent).GetMethod(nameof(ModContent.ProjectileType)).MakeGenericMethod(shield).CreateDelegate<Func<int>>();
        }
        // A class without this method makes the guard say that it is missing.
        var owner = (found ? code.GetType("CalamityEntropy.Content.Projectiles.WelkingShieldGProj") : null) ?? typeof(EntropyShots);
        var target = new MethodSpec(owner, "PreAI", false, typeof(bool), typeof(Projectile));
        _patch = new Patch(Id, [], active => state.Active = active)
        {
            MoreEdits = [new Shortcut(target, Shortcut.Part.ReturnTrue, 1, ((Func<Projectile, bool>)HitsNoShield).Method, SearchIl)],
            Dependencies =
            [
                new Dependency(new MethodSpec(tools ?? typeof(EntropyShots), "getRectCentered", true, typeof(Rectangle), typeof(Vector2), typeof(float), typeof(float)), AroundIl),
                new Dependency(new MethodSpec(typeof(Main), "get_ActivePlayers", true, typeof(ActiveEntityIterator<Player>)), ActivePlayersIl),
                new Dependency(new MethodSpec(typeof(ActiveEntityIterator<Player>.Enumerator), "MoveNext", false, typeof(bool)), MoveNextIl),
            ],
            VerifyWraps = [new Wrap(target, typeof(EntropyShots).GetMethod(nameof(Verify), Static).MakeGenericMethod(owner), SearchIl)],
            SetVerifying = verifying => state.Verifying = verifying,
        };
        return _patch;
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hooks ----

    static bool HitsNoShield(Projectile projectile)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active || state.Whole)
            return false;
        if (IsHarmless(projectile))
        {
            state.Harmless++;
            return true;
        }
        if (!NobodyHasAShield(state))
        {
            state.Full++;
            return false;
        }
        state.Short++;
        for (int slot = 0; slot <= state.LastPlayer; slot++)
        {
            var player = Main.player[slot];
            if (player.active && !IsHarmless(projectile))
                projectile.Colliding(projectile.getRect(), state.Around(player.getRect().Center.ToVector2(), Size, Size));
        }
        return true;
    }

    static bool IsHarmless(Projectile projectile) => projectile.damage <= 0 || !projectile.hostile;

    static bool NobodyHasAShield(State state)
    {
        try
        {
            if (state.LastPlayer < 0 || state.LookedUp != Main.GameUpdateCount)
                (state.LookedUp, state.LastPlayer) = (Main.GameUpdateCount, Math.Max(LastActive(), Main.myPlayer));
            int shield = state.ShieldType();
            for (int slot = 0; slot <= state.LastPlayer; slot++)
            {
                var player = Main.player[slot];
                if (player.active && player.ownedProjectileCounts[shield] > 0)
                    return false;
            }
            return true;
        }
        catch (Exception e)
        {
            // Nothing has happened yet. If the search runs into the same, it does so by itself.
            _guard.ReportException(_patch, e);
            return false;
        }
    }

    static int LastActive()
    {
        int slot = Main.maxPlayers - 1;
        while (slot >= 0 && !Main.player[slot].active)
            slot--;
        return slot;
    }

    /// <summary>Only in place during verify mode.</summary>
    static bool Verify<T>(Func<T, Projectile, bool> original, T part, Projectile projectile)
    {
        var state = _state;
        if (!state.Active || !state.Verifying || !Program.IsMainThread)
            return original(part, projectile);
        bool harmless = IsHarmless(projectile), skip = harmless || NobodyHasAShield(state);
        bool forgotten = skip && !harmless && LastActive() > state.LastPlayer;
        var before = StateOf(projectile);
        bool answer;
        state.Whole = true;
        try
        {
            answer = original(part, projectile);
        }
        finally
        {
            state.Whole = false;
        }
        if (skip)
        {
            state.Verified++;
            if (forgotten || !answer || StateOf(projectile) != before)
            {
                state.Mismatched++;
                _guard.TurnOff(_patch, PatchReason.CheckFailed, $"projectile {projectile.type}");
            }
        }
        return answer;
    }

    /// <summary>Everything the shield changes.</summary>
    static (Vector2, bool, bool, int, int) StateOf(Projectile projectile) =>
        (projectile.velocity, projectile.hostile, projectile.friendly, projectile.owner, projectile.damage);
}
