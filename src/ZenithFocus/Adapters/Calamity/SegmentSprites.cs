using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// In the second phase of Infernum's Devourer of Gods, every part of its body looks up four images by name and draws six
/// sprites. Four belong to its antimatter form and two to its usual form, and most of the time one form is fully transparent.
/// This draws the same sprites without those, and keeps the images.
/// </summary>
// NoJIT: see NullProbe.
[NoJIT]
internal static class SegmentSprites
{
    public const string Id = "segment-sprites";

    const string ModName = "InfernumMode";

    const string Folder = "InfernumMode/Content/BehaviorOverrides/BossAIs/DoG/DoGP2";

    /// <summary>The four images of one part, looked up again whenever the game has unloaded one.</summary>
    sealed class Images(string part)
    {
        readonly Asset<Texture2D>[] _found = new Asset<Texture2D>[4];

        public Texture2D Usual => Get(0, "");
        public Texture2D UsualGlow => Get(1, "Glow");
        public Texture2D Antimatter => Get(2, "Antimatter");
        public Texture2D AntimatterGlow => Get(3, "GlowAntimatter");

        Texture2D Get(int index, string name)
        {
            if (_found[index] is not { IsLoaded: true })
                _found[index] = ModContent.Request<Texture2D>(Folder + part + name, AssetRequestMode.ImmediateLoad);
            return _found[index].Value;
        }
    }

    sealed class State
    {
        public volatile bool Active;
        public Func<bool> InPhase2;

        /// <summary>From 0, the usual form, to 1, the antimatter form.</summary>
        public Func<float> Fade;

        /// <summary>Everything the mods have registered for all enemies. Null when it has been looked at.</summary>
        public Func<IEnumerable<GlobalNPC>> Registered;

        /// <summary>Classes that say in which color an enemy is drawn, if somebody makes an object of them.</summary>
        public Type[] MadeByOthers;

        public readonly Images Body = new("Body"), Tail = new("Tail");
        public long LeftOut, Drawn, Whole;
    }

    // InfernumMode 2.0.1.35
    const string BodyIl = "359A9CC91E8C041FFEF5E9D01D375F21";
    const string TailIl = "95193658736EEFB9A4211860624F0D6B";
    const string PhaseIl = "C3043F43DF2F789D1D7537EEA4C5453C";
    const string FadeIl = "F7179B9F2C9A2D5A80803EC50E588CB3";

    // tModLoader 1.4.4.9, build 2026.10.3.1
    const string ColorIl = "05D3DB4FBDF5ECEA433162AE30451D5E";
    const string ColorOfPartIl = "126A9D0CDF8FDFF0A235AABB4F408870";
    const string ColorOfModsIl = "E20BA097C9B1403C108C13F36C6A7F31";
    const string DrawIl = "0814AB4D42CE59AE095277035CDC59BD";

    /// <summary>
    /// The mods that say in which color an enemy is drawn: CalValEX 9.2, CalamityMod 2.2.4, InfernumMode 2.0.1.35. For the
    /// Devourer of Gods they only answer, so nobody notices when they are asked less often.
    /// </summary>
    static readonly string[] KnownColors =
    [
        "DAE9B3E8571710D3A30980A22FEB8198",
        "082DE639890B4487E2534D92B69DA1F9",
        "5578F87B96D4C69B20973EB2855973DF",
        // VisualNpc: says nothing for any enemy, the same code as the answer an enemy inherits.
        ColorOfPartIl,
    ];

    static State _state;
    static PatchManager _guard;
    static Patch _patch;

    /// <summary>Sprites nobody could have seen.</summary>
    public static long Skipped => _state?.LeftOut ?? 0;

    /// <summary>In the order of the text Status.SegmentSpritesCounts.</summary>
    public static object[] Counts => [_state.LeftOut, _state.Drawn, _state.Whole];

    /// <summary>Returns null when the mod is not loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    /// <param name="modTypes">Every class of every loaded mod.</param>
    /// <param name="registered">Once loading has finished: all objects of such classes that are in use.</param>
    public static Patch Create(PatchManager guard, Func<string, Assembly> codeOf, IEnumerable<Type> modTypes, Func<IEnumerable<GlobalNPC>> registered)
    {
        if (codeOf(ModName) is not { } code)
            return null;

        var state = _state = new State();
        _guard = guard;
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const string Space = "InfernumMode.Content.BehaviorOverrides.BossAIs.DoG.";
        var head = code.GetType(Space + "DoGPhase2HeadBehaviorOverride");
        var (phase, fade) = (head?.GetMethod("get_InPhase2", Static, []), head?.GetMethod("get_FadeToAntimatterForm", Static, []));
        bool found = phase?.ReturnType == typeof(bool) && fade?.ReturnType == typeof(float);
        if (found)
            (state.InPhase2, state.Fade) = (phase.CreateDelegate<Func<bool>>(), fade.CreateDelegate<Func<float>>());
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        var colors = modTypes.Where(type => type.IsSubclassOf(typeof(GlobalNPC)) && !type.ContainsGenericParameters)
            .Where(type => type.GetMethod("GetAlpha", Own, [typeof(NPC), typeof(Color)]) != null)
            // The game cannot make an object of a class whose constructor wants something. Daybreak has one for every hook,
            // and makes an object only for a mod that asks for that hook.
            .ToLookup(type => type.IsAbstract || type.GetConstructor(Own, []) != null);
        (state.Registered, state.MadeByOthers) = (registered, [.. colors[false]]);
        _patch = new Patch(Id, [], active => state.Active = active)
        {
            MoreEdits = [Part("Body", DrawBody, BodyIl), Part("Tail", DrawTail, TailIl)],
            Dependencies =
            [
                new Dependency(new MethodSpec(head ?? typeof(SegmentSprites), "get_InPhase2", true, typeof(bool)), PhaseIl),
                new Dependency(new MethodSpec(head ?? typeof(SegmentSprites), "get_FadeToAntimatterForm", true, typeof(float)), FadeIl),
                new Dependency(new MethodSpec(typeof(NPC), nameof(NPC.GetAlpha), false, typeof(Color), typeof(Color)), ColorIl),
                new Dependency(new MethodSpec(typeof(NPCLoader), "GetAlpha", true, typeof(Color?), typeof(NPC), typeof(Color)), ColorOfModsIl),
                // Calamity's two parts do not say anything about their color, so this finds what they inherit.
                .. new[] { "Body", "Tail" }.Select(name =>
                    codeOf("CalamityMod")?.GetType("CalamityMod.NPCs.DevourerofGods.DevourerofGods" + name)?.GetMethod("GetAlpha", [typeof(Color)]))
                    .Select(own => new Dependency(own == null ? new MethodSpec(typeof(SegmentSprites), "GetAlpha", false, typeof(Color?)) : MethodSpec.Of(own), ColorOfPartIl)),
                new Dependency(new MethodSpec(typeof(SpriteBatch), nameof(SpriteBatch.Draw), false, typeof(void), typeof(Texture2D), typeof(Vector2), typeof(Rectangle?), typeof(Color),
                    typeof(float), typeof(Vector2), typeof(float), typeof(SpriteEffects), typeof(float)), DrawIl),
                .. colors[true].Select(type => new Dependency(MethodSpec.Of(type.GetMethod("GetAlpha", Own, [typeof(NPC), typeof(Color)])), KnownColors)),
            ],
        };
        return _patch;

        // A class without this method makes the guard say that it is missing.
        Shortcut Part(string name, Func<NPC, SpriteBatch, Color, bool> draw, string fingerprint) =>
            new(new MethodSpec((found ? code.GetType($"{Space}DoGPhase1{name}BehaviorOverride") : null) ?? typeof(SegmentSprites), "PreDraw", false, typeof(bool), typeof(NPC), typeof(SpriteBatch), typeof(Color)),
                Shortcut.Part.ReturnFalse, 1, draw.Method, fingerprint);
    }

    public static void Clear()
    {
        _state = null;
        _guard = null;
        _patch = null;
    }

    // ---- The hooks ----

    static bool DrawBody(NPC npc, SpriteBatch spriteBatch, Color lightColor) => Draw(_state.Body, npc, lightColor);

    static bool DrawTail(NPC npc, SpriteBatch spriteBatch, Color lightColor) => Draw(_state.Tail, npc, lightColor);

    static bool Draw(Images images, NPC npc, Color lightColor)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(_patch);
        var state = _state;
        if (!state.Active || !state.InPhase2() || !KnowsAllColors(state))
            return false;
        try
        {
            DrawPhase2(state, images, npc, lightColor);
            return true;
        }
        catch (Exception e) when (_guard.ReportException(_patch, e))
        {
            // Never reached: the exception travels on, as it would without us.
            throw;
        }
    }

    /// <summary>Looks once, because nothing can be registered after loading.</summary>
    static bool KnowsAllColors(State state)
    {
        if (state.Registered is not { } registered)
            return true;
        if (state.MadeByOthers.Length > 0 && registered().FirstOrDefault(part => state.MadeByOthers.Any(type => type.IsInstanceOfType(part))) is { } unknown)
        {
            _guard.TurnOff(_patch, PatchReason.ForeignSideEffect, $"{unknown.Mod?.Name}, {unknown.GetType().Name}");
            return false;
        }
        state.Registered = null;
        return true;
    }

    /// <param name="strength">By which the colors of one of the two forms are multiplied.</param>
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool IsGone(float strength) => strength == 0f;

    /// <summary>What Infernum does in the second phase, in the same order.</summary>
    static void DrawPhase2(State state, Images images, NPC npc, Color lightColor)
    {
        npc.scale = 1f;
        float fade = state.Fade();
        var (usual, usualGlow, antimatter, antimatterGlow) = (images.Usual, images.UsualGlow, images.Antimatter, images.AntimatterGlow);
        var position = npc.Center - Main.screenPosition;
        var origin = usual.Size() * 0.5f;
        // Times 0 is exactly 0 for every part of a color.
        bool mayLeaveOut = InvisibleSprites.LeaveNoTrace(Main.spriteBatch), noAntimatter = mayLeaveOut && IsGone(fade), noUsual = mayLeaveOut && IsGone(1f - fade);
        if (!mayLeaveOut)
            state.Whole++;

        if (!noAntimatter)
        {
            float pulse = (Main.GlobalTimeWrappedHourly * 0.43f + npc.whoAmI * 0.13f) % 1f;
            float otherPulse = (Main.GlobalTimeWrappedHourly * 0.31f + npc.whoAmI * 0.09f) % 1f;
            Color cyan = Color.Cyan, fuchsia = Color.Fuchsia;
            cyan.A = 84;
            fuchsia.A = 92;
            Sprite(antimatter, npc.GetAlpha(cyan) * fade * (1f - pulse) * 0.84f, npc.scale * (1f + pulse * 0.4f));
            Sprite(antimatter, npc.GetAlpha(fuchsia) * fade * (1f - otherPulse) * 0.6f, npc.scale * (1f + otherPulse * 1.2f));
        }
        if (!noUsual)
        {
            Sprite(usual, npc.GetAlpha(lightColor) * (1f - fade), npc.scale);
            Sprite(usualGlow, npc.GetAlpha(Color.White) * (1f - fade), npc.scale);
        }
        if (!noAntimatter)
        {
            Sprite(antimatter, npc.GetAlpha(Color.White) * fade, npc.scale);
            Sprite(antimatterGlow, npc.GetAlpha(Color.White) * fade, npc.scale);
        }
        int leftOut = (noAntimatter ? 4 : 0) + (noUsual ? 2 : 0);
        state.LeftOut += leftOut;
        state.Drawn += 6 - leftOut;

        void Sprite(Texture2D image, Color color, float scale) =>
            Main.spriteBatch.Draw(image, position, null, color, npc.rotation, origin, scale, SpriteEffects.None, 0f);
    }
}
