using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using ReLogic.Content;
using ZenithFocusLoad.Content;
using Terraria;
using Terraria.DataStructures;
using Terraria.GameContent;
using Terraria.Graphics.Shaders;
using Terraria.ID;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

/// <summary>
/// Spends the per-frame draw budgets. Entities take from the budget first, inside their own PreDraw like real mods;
/// what they did not use is drawn after the tiles, so the knobs also work with no entities at all.
/// </summary>
internal static class DrawLoad
{
	private const int SpritesPerBlock = 8;

	private static Asset<Texture2D> glow;
	private static int restarts, immediates;

	public static int LastRestarts { get; private set; }
	public static int LastImmediates { get; private set; }

	public static Texture2D Glow => (glow ??= ModContent.Request<Texture2D>("Terraria/Images/Extra_98", AssetRequestMode.ImmediateLoad)).Value;

	public static bool TakeRestart()
	{
		if (restarts >= Knobs.Get(Knob.Restart))
			return false;
		restarts++;
		return true;
	}

	public static bool TakeImmediate(int sprites)
	{
		if (immediates + sprites > Knobs.Get(Knob.Immediate))
			return false;
		immediates += sprites;
		return true;
	}

	/// <summary>Same arguments as vanilla entity drawing (Main.DrawProjectiles, DoDraw_DrawNPCsOverTiles).</summary>
	public static void Begin(SpriteSortMode mode, BlendState blend)
		=> Main.spriteBatch.Begin(mode, blend, Main.DefaultSamplerState, DepthStencilState.None, Main.Rasterizer, null, Main.Transform);

	public static void Switch(SpriteSortMode mode, BlendState blend)
	{
		Main.spriteBatch.End();
		Begin(mode, blend);
	}

	/// <summary>Additive glow the way mods do it: restart the shared batch, draw, restart it back.</summary>
	public static void DrawGlow(Vector2 screenPosition, Color color, float scale)
	{
		bool restart = TakeRestart();
		if (restart)
			Switch(SpriteSortMode.Deferred, BlendState.Additive);
		else
			color.A = 0; // premultiplied alpha: the cheap way to get the same look
		Texture2D texture = Glow;
		Main.spriteBatch.Draw(texture, screenPosition, null, color, 0f, texture.Size() / 2f, scale, SpriteEffects.None, 0f);
		Main.spriteBatch.Draw(texture, screenPosition, null, color, MathHelper.PiOver2, texture.Size() / 2f, scale, SpriteEffects.None, 0f);
		if (restart)
			Switch(SpriteSortMode.Deferred, BlendState.AlphaBlend);
	}

	/// <summary>Afterimages plus the main sprite. When the Immediate budget allows, every sprite is dyed on its own.</summary>
	public static void DrawAfterimages(Entity entity, Texture2D texture, Rectangle frame, Vector2[] trail, float rotation, Color color, float scale, SpriteEffects effects)
	{
		const int Copies = 5;
		bool dyed = TakeImmediate(Copies + 1);
		if (dyed)
			Switch(SpriteSortMode.Immediate, BlendState.AlphaBlend);

		Vector2 half = entity.Size / 2f, origin = frame.Size() / 2f;
		for (int i = Copies; i >= 0; i--) {
			Vector2 at = i == 0 || i >= trail.Length || trail[i] == Vector2.Zero ? entity.position : trail[i];
			var data = new DrawData(texture, at + half - Main.screenPosition, frame, color * (1f - i * 0.15f), rotation, origin, scale, effects);
			if (dyed)
				Dye()?.Apply(entity, data);
			data.Draw(Main.spriteBatch);
		}

		if (dyed)
			Switch(SpriteSortMode.Deferred, BlendState.AlphaBlend);
	}

	private static ArmorShaderData Dye() => GameShaders.Armor.GetShaderFromItemId(ItemID.FlameDye);

	/// <summary>Called once per drawn frame, after the tiles and with no batch open.</summary>
	public static void EndWindow()
	{
		if (Session.Active) {
			DrawUnusedRestarts();
			DrawUnusedImmediates();
		}
		LastRestarts = restarts;
		LastImmediates = immediates;
		restarts = immediates = 0;
	}

	private static void DrawUnusedRestarts()
	{
		if (restarts >= Knobs.Get(Knob.Restart))
			return;
		Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend);
		for (int i = 0; restarts < Knobs.Get(Knob.Restart); i++)
			DrawGlow(Spot(i), new Color(40, 60, 90), 0.3f);
		Main.spriteBatch.End();
	}

	private static void DrawUnusedImmediates()
	{
		int left = Knobs.Get(Knob.Immediate) - immediates;
		Texture2D texture = TextureAssets.Projectile[LoadContent.Ring].Value;
		for (int i = 0; i < left;) {
			Begin(SpriteSortMode.Immediate, BlendState.AlphaBlend);
			for (int n = 0; n < SpritesPerBlock && i < left; n++, i++) {
				var data = new DrawData(texture, Spot(i), null, Color.White * 0.4f, i * 0.1f, texture.Size() / 2f, 0.5f, SpriteEffects.None);
				Dye()?.Apply(Main.LocalPlayer, data);
				data.Draw(Main.spriteBatch);
			}
			Main.spriteBatch.End();
		}
		immediates += Math.Max(left, 0);
	}

	private static Vector2 Spot(int i) => new(i * 197 % Main.screenWidth, i * 89 % Main.screenHeight);

	public static void Unload() => glow = null;
}
