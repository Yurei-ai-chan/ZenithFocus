using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Microsoft.Xna.Framework;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// CalamityEntropy has a collision test for every projectile, but an opinion only about the few it has given a target.
/// Without one, the two rectangles decide, and <see cref="HitFilter"/> need not ask.
/// </summary>
/// <remarks>
/// The number of the target is read again for every question and every stretch of <see cref="HitJump"/>, because a hit can
/// change it. After that no code of a mod runs until the rectangles are compared.
/// <para>The patch changes nothing. It is there so that the guard watches the test: once another mod hooks or edits it, it may
/// have an opinion after all, and is asked like any other.</para>
/// </remarks>
// NoJIT: see NullProbe.
[NoJIT]
internal static class OptInTest
{
    public const string Id = "hit-opt-in";

    // CalamityEntropy 4.3
    internal static ReviewedMethod Test => new("CalamityEntropy", "CalamityEntropy.Common.EGlobalProjectile", "Colliding", "C738B586AB66D49F4F35AB9B912206B1");

    const string TargetField = "hittingTarget";

    // tModLoader 1.4.4.9, build 2026.10.3.1. Answers nothing. The test ends with it.
    const string NoAnswerIl = "B2409209BE2DA8BFCC369EA9921AECD7";

    /// <summary>Returns null when the mod is not loaded. Call it in Mod.Load, where other mods' code is first available.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public static Patch Create(Func<string, Assembly> codeOf) => Create(codeOf, Test);

    internal static Patch Create(Func<string, Assembly> codeOf, ReviewedMethod test)
    {
        if (codeOf(test.Assembly) is not { } code)
            return null;

        var state = HitFilter._state;
        // Without the class, the guard says that the method is missing.
        var owner = code.GetType(test.Type) ?? typeof(OptInTest);
        Type[] parameters = [typeof(Projectile), typeof(Rectangle), typeof(Rectangle)];
        var method = new MethodSpec(owner, test.Name, false, typeof(bool?), parameters);
        // Whatever the settings say: code that nobody has read has to be asked.
        bool read = test.Is(method.Find());
        if (read)
            (state.OptInClass, state.HasOptedOut) = (owner, ReadHasOptedOut(owner.GetField(TargetField)));
        return new Patch(Id, [], watched => state.OptInWatched = watched)
        {
            Dependencies =
            [
                new Dependency(method, read ? [IlFingerprint.Compute(method.Find())] : []),
                new Dependency(new MethodSpec(typeof(GlobalProjectile), "Colliding", false, typeof(bool?), parameters), NoAnswerIl),
            ],
        };
    }

    /// <summary>The class with the test, or null. After every mod has loaded its content.</summary>
    public static GlobalProjectile Find(HitFilter.State state, IEnumerable<GlobalProjectile> globalProjectiles)
    {
        var found = state.OptInClass == null ? null : globalProjectiles.FirstOrDefault(global => global.GetType() == state.OptInClass);
        // Below 0 there is one object for all projectiles, which is not what was read.
        state.OptInIndex = found?.PerEntityIndex ?? -1;
        return state.OptInIndex < 0 ? null : found;
    }

    public static bool HasNoOpinion(HitFilter.State state, Projectile projectile)
    {
        if (!state.OptInWatched)
            return false;
        ReadOnlySpan<GlobalProjectile> globals = projectile.EntityGlobals;
        return (uint)state.OptInIndex < (uint)globals.Length && state.HasOptedOut(globals[state.OptInIndex]);
    }

    /// <summary>global => global is TheClass found &amp;&amp; found.target &lt; 0, for a class the compiler does not know.</summary>
    static Func<GlobalProjectile, bool> ReadHasOptedOut(FieldInfo target)
    {
        var global = Expression.Parameter(typeof(GlobalProjectile));
        var found = Expression.Variable(target.DeclaringType);
        return Expression.Lambda<Func<GlobalProjectile, bool>>(Expression.Block([found],
            Expression.Assign(found, Expression.TypeAs(global, found.Type)),
            Expression.AndAlso(Expression.ReferenceNotEqual(found, Expression.Constant(null)),
                Expression.LessThan(Expression.Field(found, target), Expression.Constant(0)))), global).Compile();
    }
}
