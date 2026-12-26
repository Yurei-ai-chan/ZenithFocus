using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework.Graphics;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>When a sprite whose color is 0 in all four parts, also in its alpha, can be left out.</summary>
// NoJIT: see NullProbe.
[NoJIT]
internal static class InvisibleSprites
{
    /// <summary>
    /// The three usual blend states add nothing for such a sprite. Another one may, and so may an effect, or a change of the
    /// graphics state that a mod made for a batch that draws at once.
    /// </summary>
    public static bool LeaveNoTrace(SpriteBatch batch)
    {
        var blend = BlendOf(batch);
        return (blend == BlendState.AlphaBlend || blend == BlendState.NonPremultiplied || blend == BlendState.Additive)
            && EffectOf(batch) == null && SortingOf(batch) == SpriteSortMode.Deferred && DepthOf(batch) == DepthStencilState.None;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "blendState")]
    static extern ref BlendState BlendOf(SpriteBatch batch);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "customEffect")]
    static extern ref Effect EffectOf(SpriteBatch batch);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "sortMode")]
    static extern ref SpriteSortMode SortingOf(SpriteBatch batch);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "depthStencilState")]
    static extern ref DepthStencilState DepthOf(SpriteBatch batch);
}
