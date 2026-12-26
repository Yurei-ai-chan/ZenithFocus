using System.Collections.Generic;
using System.Runtime.CompilerServices;
using DrawTests;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.ModLoader;

// Same names and same order of calls as in the mods, so that the patch can be tried without them. RealModTests looks at
// the real ones.

namespace CalamityHunt.Common.Systems
{
    sealed class TileEdgeHighlight : ModSystem
    {
        internal float _fade;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void CombineTileTargets(On_Main.orig_UpdateAtmosphereTransparencyToSkyColor orig)
        {
            orig();
            IdleOutlineTests.Write("player");
            Main.tileBatch.Begin();
            for (int x = -2; x < 2; x++)
            {
                if (WorldGen.InWorld(x + 100, x < 0 ? -1 : 100, 0))
                    IdleOutlineTests.Write("tile");
            }
            IdleOutlineTests.Write("end");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        void DrawHighlight(On_Main.orig_DrawPlayers_AfterProjectiles orig, Main self)
        {
            orig(self);
            if (_fade > 0.01f)
                IdleOutlineTests.Write("outline");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void PostUpdateDusts() => _fade -= 0.1f;
    }
}

namespace CalamityMod.Graphics.Metaballs
{
    abstract class Metaball
    {
        public abstract void DrawInstances();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public virtual void PrepareSpriteBatch(SpriteBatch batch)
        {
        }
    }

    sealed class ScalArenaMetaball : Metaball
    {
        internal sealed class Particle(Vector2 center, Vector2 velocity, float size)
        {
            public Vector2 Center = center, Velocity = velocity, Scale = Vector2.One;
            public float Size = size, rotation = 0;
            public Texture2D TextureToUse = null;
            public int CurrentFrame = 0, MaxFrames = 1;
        }

        internal static List<Particle> Particles { get; } = [];

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void PrepareSpriteBatch(SpriteBatch batch) => base.PrepareSpriteBatch(batch);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public override void DrawInstances()
        {
            var usual = ModContent.Request<Texture2D>("CalamityMod/ExtraTextures/BasicCircle").Value;
            foreach (var particle in Particles)
            {
                var image = particle.TextureToUse ?? usual;
                var part = image.Frame(1, particle.MaxFrames, 0, particle.CurrentFrame);
                Main.spriteBatch.Draw(image, particle.Center - Main.screenPosition, part, Color.White, particle.rotation, part.Size() / 2, particle.Scale * particle.Size / image.Width, SpriteEffects.None, 0);
            }
        }
    }

    sealed class MetaballManager : ModSystem
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void PrepareMetaballTargets()
        {
            var arena = new ScalArenaMetaball();
            arena.PrepareSpriteBatch(Main.spriteBatch);
            arena.DrawInstances();
        }
    }
}
