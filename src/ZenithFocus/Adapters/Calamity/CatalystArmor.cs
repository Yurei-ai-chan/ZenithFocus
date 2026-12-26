using System;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using ZenithFocus.Guard;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// CatalystMod gives augmented Auric Tesla armor another look. It changes the player in the middle of a drawing, after the
/// game has decided about hair and skin with the old look, so only the next drawing in the same frame is right from the
/// start. While a player wears such armor, no hidden drawing may be left out.
/// </summary>
[NoJIT]
internal sealed class CatalystArmor
{
    const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // CatalystMod 1.1.8
    const string ModifyDrawInfoIl = "B7DC0B96D9C87640AED006705E26FB38";

    readonly Func<Player, bool> _isWorn = _ => false;

    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    public CatalystArmor(Func<string, Assembly> codeOf)
    {
        if (codeOf("CatalystMod") is not { } code)
            return;
        var wearer = code.GetType("CatalystMod.Items.AugmentPlayer");
        var item = code.GetType("CatalystMod.Items.CatalystItem");
        var pieces = wearer?.GetFields(Fields).Where(field => field.FieldType == typeof(bool) && field.Name.StartsWith("AugAuric")).ToArray();
        var augmented = item?.GetField("augmented", Fields);
        if (pieces is not { Length: 7 } || augmented?.FieldType != typeof(bool) || !wearer.IsSubclassOf(typeof(ModPlayer)) || !item.IsSubclassOf(typeof(GlobalItem)))
        {
            IsUnknown = true;
            return;
        }
        var player = Expression.Parameter(typeof(Player));
        _isWorn = Expression.Lambda<Func<Player, bool>>(Expression.OrElse(
            Expression.Call(typeof(CatalystArmor), nameof(HasEffect), [wearer], player, AnyOf(wearer, pieces)),
            Expression.Call(typeof(CatalystArmor), nameof(HasItem), [item], player, AnyOf(item, augmented))), player).Compile();
        Dependencies = [new Dependency(new MethodSpec(wearer, "ModifyDrawInfo", false, typeof(void), typeof(PlayerDrawSet).MakeByRefType()), ModifyDrawInfoIl)];
    }

    /// <summary>The mod is there, but not what this knows about.</summary>
    public bool IsUnknown { get; }

    public Dependency[] Dependencies { get; } = [];

    /// <summary>Also true for some armor that keeps its look.</summary>
    public bool IsWornBy(Player player) => _isWorn(player);

    static LambdaExpression AnyOf(Type owner, params FieldInfo[] fields)
    {
        var from = Expression.Parameter(owner);
        return Expression.Lambda(typeof(Func<,>).MakeGenericType(owner, typeof(bool)),
            fields.Select(field => (Expression)Expression.Field(from, field)).Aggregate(Expression.OrElse), from);
    }

    static bool HasEffect<T>(Player player, Func<T, bool> has) where T : ModPlayer => player.TryGetModPlayer(out T found) && has(found);

    /// <summary>Helmet, body armor and leggings, and the same as vanity.</summary>
    static bool HasItem<T>(Player player, Func<T, bool> has) where T : GlobalItem
    {
        foreach (int slot in (ReadOnlySpan<int>)[0, 1, 2, 10, 11, 12])
        {
            if (player.armor[slot] is { IsAir: false } item && item.TryGetGlobalItem(out T found) && has(found))
                return true;
        }
        return false;
    }
}
