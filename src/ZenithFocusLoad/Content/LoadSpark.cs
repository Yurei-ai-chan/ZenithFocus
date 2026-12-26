using Microsoft.Xna.Framework;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad.Content;

/// <summary>Modded dust with its own update and light. Null texture means it uses the vanilla dust sheet.</summary>
public sealed class LoadSpark : ModDust
{
	public override string Texture => null;

	public override void OnSpawn(Dust dust)
	{
		int column = DustID.Electric;
		dust.frame = new Rectangle(column * 10 % 1000, column * 10 / 1000 * 30 + dust.dustIndex % 3 * 10, 8, 8);
	}

	public override bool Update(Dust dust)
	{
		dust.position += dust.velocity;
		dust.velocity *= 0.97f;
		dust.rotation += dust.velocity.X * 0.1f;
		dust.scale -= 0.012f;
		Lighting.AddLight(dust.position, 0.05f * dust.scale, 0.15f * dust.scale, 0.2f * dust.scale);
		if (dust.scale < 0.3f)
			dust.active = false;
		return false;
	}
}
