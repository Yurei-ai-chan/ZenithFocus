using System;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad.Content;

/// <summary>Type ids and the fixed mix used to fill each group.</summary>
public sealed class LoadContent : ModSystem
{
	internal static int Ring, Bolt, Blade, Glow, Spark;

	internal static int[] NpcPattern = Array.Empty<int>();
	internal static int[] TargetPattern = Array.Empty<int>();
	internal static int[] ProjectilePattern = Array.Empty<int>();

	public override void PostSetupContent()
	{
		Ring = ModContent.ProjectileType<RingBullet>();
		Bolt = ModContent.ProjectileType<HomingBolt>();
		Blade = ModContent.ProjectileType<TrailBlade>();
		Glow = ModContent.ProjectileType<GlowOrb>();
		Spark = ModContent.DustType<LoadSpark>();
		NpcPattern = new[] { ModContent.NPCType<Hunter>(), ModContent.NPCType<Caster>(), ModContent.NPCType<Orbiter>() };
		TargetPattern = new[] { ModContent.NPCType<LifeTarget>() };
		// 3 hostile ring shots, 2 homing bolts, 1 vertex-trail blade, 2 harmless glows (telegraphs and effects are often projectiles).
		ProjectilePattern = new[] { Ring, Bolt, Ring, Blade, Ring, Bolt, Glow, Glow };
	}

	internal static string NpcTexture(int type) => $"Terraria/Images/NPC_{type}";

	internal static string ProjectileTexture(int type) => $"Terraria/Images/Projectile_{type}";
}
