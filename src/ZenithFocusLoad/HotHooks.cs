using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.Graphics.Effects;
using Terraria.Graphics.Light;

namespace ZenithFocusLoad;

/// <summary>
/// Pass-through On detours on the places real packs hook most. The bodies do nothing on purpose: the cost under
/// test is the detour proxy itself, and GetTileLight runs on worker threads.
/// </summary>
internal static class HotHooks
{
	public const int Max = 128;

	private static readonly List<Action> undo = new();

	public static int Installed => undo.Count;

	// Mix follows a hook list from a real 2025-05 pack: DrawProjectiles 18, DrawNPCs 16, DrawDust 10, AddLight 7,
	// EndCapture 6, DoUpdate 5, NewGore 5, GetColor 4, GetTileLight 4, UpdateNPC 3. 64 hooks come close to it.
	public static void Install(int count)
	{
		for (int i = 0; i < count; i++) {
			// One object per detour, so every layer is a separate delegate.
			var d = new Detour();
			switch (i % 16) {
				case 0 or 6 or 11:
					On_Main.DrawProjectiles += d.DrawProjectiles;
					undo.Add(() => On_Main.DrawProjectiles -= d.DrawProjectiles);
					break;
				case 1 or 7 or 12:
					On_Main.DrawNPCs += d.DrawNPCs;
					undo.Add(() => On_Main.DrawNPCs -= d.DrawNPCs);
					break;
				case 2:
					On_TileLightScanner.GetTileLight += d.GetTileLight;
					undo.Add(() => On_TileLightScanner.GetTileLight -= d.GetTileLight);
					break;
				case 3 or 13:
					On_Lighting.AddLight_int_int_float_float_float += d.AddLight;
					undo.Add(() => On_Lighting.AddLight_int_int_float_float_float -= d.AddLight);
					break;
				case 4 or 10:
					On_Main.DrawDust += d.DrawDust;
					undo.Add(() => On_Main.DrawDust -= d.DrawDust);
					break;
				case 5:
					On_Lighting.GetColor_int_int += d.GetColor;
					undo.Add(() => On_Lighting.GetColor_int_int -= d.GetColor);
					break;
				case 8:
					On_NPC.UpdateNPC += d.UpdateNPC;
					undo.Add(() => On_NPC.UpdateNPC -= d.UpdateNPC);
					break;
				case 9:
					On_FilterManager.EndCapture += d.EndCapture;
					undo.Add(() => On_FilterManager.EndCapture -= d.EndCapture);
					break;
				case 14:
					On_Gore.NewGore_IEntitySource_Vector2_Vector2_int_float += d.NewGore;
					undo.Add(() => On_Gore.NewGore_IEntitySource_Vector2_Vector2_int_float -= d.NewGore);
					break;
				case 15:
					On_Main.DoUpdate += d.DoUpdate;
					undo.Add(() => On_Main.DoUpdate -= d.DoUpdate);
					break;
			}
		}
	}

	public static void Uninstall()
	{
		for (int i = undo.Count - 1; i >= 0; i--)
			undo[i]();
		undo.Clear();
	}

	private sealed class Detour
	{
		public void DrawProjectiles(On_Main.orig_DrawProjectiles orig, Main self) => orig(self);

		public void DrawNPCs(On_Main.orig_DrawNPCs orig, Main self, bool behindTiles) => orig(self, behindTiles);

		public void DrawDust(On_Main.orig_DrawDust orig, Main self) => orig(self);

		public void DoUpdate(On_Main.orig_DoUpdate orig, Main self, ref GameTime gameTime) => orig(self, ref gameTime);

		public void UpdateNPC(On_NPC.orig_UpdateNPC orig, NPC self, int i) => orig(self, i);

		public void GetTileLight(On_TileLightScanner.orig_GetTileLight orig, TileLightScanner self, int x, int y, out Vector3 outputColor)
			=> orig(self, x, y, out outputColor);

		public void AddLight(On_Lighting.orig_AddLight_int_int_float_float_float orig, int i, int j, float r, float g, float b)
			=> orig(i, j, r, g, b);

		public Color GetColor(On_Lighting.orig_GetColor_int_int orig, int x, int y) => orig(x, y);

		public void EndCapture(On_FilterManager.orig_EndCapture orig, FilterManager self, RenderTarget2D finalTexture,
			RenderTarget2D screenTarget1, RenderTarget2D screenTarget2, Color clearColor)
			=> orig(self, finalTexture, screenTarget1, screenTarget2, clearColor);

		public int NewGore(On_Gore.orig_NewGore_IEntitySource_Vector2_Vector2_int_float orig, IEntitySource source,
			Vector2 position, Vector2 velocity, int type, float scale)
			=> orig(source, position, velocity, type, scale);
	}
}
