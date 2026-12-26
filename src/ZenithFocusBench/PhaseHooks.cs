using System;
using System.Collections.Generic;
using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using MonoMod.RuntimeDetour;
using ZenithFocus.Shared;
using Terraria;
using Terraria.Graphics;
using Terraria.Graphics.Effects;
using Terraria.Graphics.Renderers;
using Terraria.ModLoader;

namespace ZenithFocusBench
{
	/// <summary>Wraps whole functions only: every hook calls the original exactly once with unchanged arguments.</summary>
	internal static class PhaseHooks
	{
		private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

		private delegate void GameMethod(Game self);
		private delegate void GameHook(GameMethod orig, Game self);
		private delegate void StaticHook(Action orig);

		private static List<Hook> _hooks;
		private static DetourConfig _outermost;

		public static List<HookStatus> Table { get; private set; }

		public static bool TickInstalled => Table[HookId.Tick].Installed;

		public static void Install()
		{
			_hooks = new List<Hook>(HookId.Count);
			Table = HookId.CreateTable();
			// Hooks with a configuration run outside those without one, and the highest priority outside the rest.
			_outermost = new DetourConfig(nameof(ZenithFocusBench), int.MaxValue, null, null);

			// Innermost first. Hooking a function makes it a fresh compile that can no longer inline an already hooked callee,
			// so the callers have to come last.
			Add(HookId.LightTiles, typeof(Lighting), "LightTiles", (On_Lighting.hook_LightTiles)LightTiles);
			Add(HookId.DoLightTiles, typeof(Main), "DoLightTiles", (On_Main.hook_DoLightTiles)DoLightTiles);
			Add(HookId.RenderBlack, typeof(Main), "RenderBlack", (On_Main.hook_RenderBlack)RenderBlack);
			Add(HookId.RenderTiles, typeof(Main), "RenderTiles", (On_Main.hook_RenderTiles)RenderTiles);
			Add(HookId.RenderTiles2, typeof(Main), "RenderTiles2", (On_Main.hook_RenderTiles2)RenderTiles2);
			Add(HookId.RenderWalls, typeof(Main), "RenderWalls", (On_Main.hook_RenderWalls)RenderWalls);
			Add(HookId.RenderBackground, typeof(Main), "RenderBackground", (On_Main.hook_RenderBackground)RenderBackground);
			Add(HookId.RenderWater, typeof(Main), "RenderWater", (On_Main.hook_RenderWater)RenderWater);
			Add(HookId.DrawNPCs, typeof(Main), "DrawNPCs", (On_Main.hook_DrawNPCs)DrawNPCs);
			Add(HookId.DrawCachedNPCs, typeof(Main), "DrawCachedNPCs", (On_Main.hook_DrawCachedNPCs)DrawCachedNPCs);
			Add(HookId.DrawCachedProjs, typeof(Main), "DrawCachedProjs", (On_Main.hook_DrawCachedProjs)DrawCachedProjs);
			Add(HookId.DrawSuperSpecialProjectiles, typeof(Main), "DrawSuperSpecialProjectiles", (On_Main.hook_DrawSuperSpecialProjectiles)DrawSuperSpecialProjectiles);
			Add(HookId.DrawProjectiles, typeof(Main), "DrawProjectiles", (On_Main.hook_DrawProjectiles)DrawProjectiles);
			Add(HookId.DrawPlayers, typeof(LegacyPlayerRenderer), "DrawPlayers", (On_LegacyPlayerRenderer.hook_DrawPlayers)DrawPlayers);
			Add(HookId.DrawDust, typeof(Main), "DrawDust", (On_Main.hook_DrawDust)DrawDust);
			Add(HookId.DrawGore, typeof(Main), "DrawGore", (On_Main.hook_DrawGore)DrawGore);
			Add(HookId.DrawBackGore, typeof(Main), "DrawBackGore", (On_Main.hook_DrawBackGore)DrawBackGore);
			Add(HookId.DrawInterface, typeof(Main), "DrawInterface", (On_Main.hook_DrawInterface)DrawInterface);
			Add(HookId.CheckMonoliths, typeof(Main), "CheckMonoliths", (On_Main.hook_CheckMonoliths)CheckMonoliths);
			Add(HookId.EndCapture, typeof(FilterManager), "EndCapture", (On_FilterManager.hook_EndCapture)EndCapture);
			Add(HookId.DrawBG, typeof(Main), "DrawBG", (On_Main.hook_DrawBG)DrawBG);
			Add(HookId.DrawBackground, typeof(Main), "DrawBackground", (On_Main.hook_DrawBackground)DrawBackground);
			Add(HookId.DrawBackgroundBlackFill, typeof(Main), "DrawBackgroundBlackFill", (On_Main.hook_DrawBackgroundBlackFill)DrawBackgroundBlackFill);
			Add(HookId.DrawWaters, typeof(Main), "DrawWaters", (On_Main.hook_DrawWaters)DrawWaters);
			Add(HookId.DrawItems, typeof(Main), "DrawItems", (On_Main.hook_DrawItems)DrawItems);
			Add(HookId.DrawRain, typeof(Main), "DrawRain", (On_Main.hook_DrawRain)DrawRain);
			Add(HookId.DrawMap, typeof(Main), "DrawMap", (On_Main.hook_DrawMap)DrawMap);
			Add(HookId.DrawToMapSection, typeof(Main), "DrawToMap_Section", (On_Main.hook_DrawToMap_Section)DrawToMapSection);
			Add(HookId.DrawToMap, typeof(Main), "DrawToMap", (On_Main.hook_DrawToMap)DrawToMap);
			Add(HookId.PostDrawTiles, typeof(SystemLoader), "PostDrawTiles", (StaticHook)PostDrawTiles);
			Add(HookId.SectionTileFrame, typeof(WorldGen), "SectionTileFrame", (On_WorldGen.hook_SectionTileFrame)SectionTileFrame);
			Add(HookId.WallsTilesNPCs, typeof(Main), "DoDraw_WallsTilesNPCs", (On_Main.hook_DoDraw_WallsTilesNPCs)WallsTilesNPCs);

			Add(HookId.UpdateAudio, typeof(Main), "UpdateAudio", (On_Main.hook_UpdateAudio)UpdateAudio);
			Add(HookId.UpdateUIStates, typeof(Main), "UpdateUIStates", (On_Main.hook_UpdateUIStates)UpdateUIStates);
			Add(HookId.HandleInput, typeof(Main), "DoUpdate_HandleInput", (On_Main.hook_DoUpdate_HandleInput)HandleInput);
			Add(HookId.PostUpdateEverything, typeof(SystemLoader), "PostUpdateEverything", (StaticHook)PostUpdateEverything);
			Add(HookId.ConsumeMainThreadActions, typeof(Main), "ConsumeAllMainThreadActions", (On_Main.hook_ConsumeAllMainThreadActions)ConsumeMainThreadActions);
			Add(HookId.TransferCompletedAssets, typeof(ModContent), "TransferCompletedAssets", (StaticHook)TransferCompletedAssets);

			Add(HookId.DoUpdate, typeof(Main), "DoUpdate", (On_Main.hook_DoUpdate)DoUpdate);
			Add(HookId.DoDraw, typeof(Main), "DoDraw", (On_Main.hook_DoDraw)DoDraw);
			Add(HookId.EndDraw, typeof(Game), "EndDraw", (GameHook)EndDraw);
			Add(HookId.Tick, typeof(Game), "Tick", (GameHook)Tick);
		}

		public static void Uninstall()
		{
			if (_hooks != null) {
				for (int i = _hooks.Count - 1; i >= 0; i--)
					_hooks[i].Dispose();
			}
			_hooks = null;
			_outermost = null;
			Table = null;
		}

		private static void Add(int id, Type type, string name, Delegate hook)
		{
			HookStatus status = Table[id];
			try {
				MethodInfo method = type.GetMethod(name, Any) ?? throw new MissingMethodException(type.Name, name);
				_hooks.Add(new Hook(method, hook, _outermost));
				status.Installed = true;
				status.Error = "";
			}
			catch (Exception e) {
				status.Error = ZenithFocusBench.Describe(e);
				ZenithFocusBench.Warn("Measuring point " + status.Target + " was not installed: " + status.Error);
			}
		}

		private static void Tick(GameMethod orig, Game self)
		{
			if (Recorder.Attention)
				Recorder.OnFrameBoundary(self);
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			Recorder.BeginFrame(self);
			try {
				orig(self);
			}
			finally {
				Recorder.StopClock();
			}
			Recorder.EndFrame(self);
		}

		private static void DoUpdate(On_Main.orig_DoUpdate orig, Main self, ref GameTime gameTime)
		{
			if (!Recorder.Hot) {
				orig(self, ref gameTime);
				return;
			}
			int mark = Recorder.EnterUpdate();
			try {
				orig(self, ref gameTime);
			}
			finally {
				Recorder.ExitUpdate(mark);
			}
		}

		private static void DoDraw(On_Main.orig_DoDraw orig, Main self, GameTime gameTime)
		{
			if (!Recorder.Hot) {
				orig(self, gameTime);
				return;
			}
			int mark = Recorder.EnterDraw();
			try {
				orig(self, gameTime);
			}
			finally {
				Recorder.ExitDraw(mark);
			}
		}

		private static void EndDraw(GameMethod orig, Game self)
		{
			// The finished picture is still in the back buffer here; after presenting its content is undefined.
			if (Screenshot.Requested)
				Screenshot.Capture(self);
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Present, HookId.EndDraw);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void ConsumeMainThreadActions(On_Main.orig_ConsumeAllMainThreadActions orig)
		{
			if (!Recorder.Hot) {
				orig();
				return;
			}
			int mark = Recorder.Enter(BenchPhases.MainThreadActions, HookId.ConsumeMainThreadActions);
			try {
				orig();
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void TransferCompletedAssets(Action orig)
		{
			if (!Recorder.Hot) {
				orig();
				return;
			}
			int mark = Recorder.Enter(BenchPhases.AssetTransfer, HookId.TransferCompletedAssets);
			try {
				orig();
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void UpdateAudio(On_Main.orig_UpdateAudio orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Audio, HookId.UpdateAudio);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void UpdateUIStates(On_Main.orig_UpdateUIStates orig, GameTime gameTime)
		{
			if (!Recorder.Hot) {
				orig(gameTime);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.InputUi, HookId.UpdateUIStates);
			try {
				orig(gameTime);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void HandleInput(On_Main.orig_DoUpdate_HandleInput orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.InputUi, HookId.HandleInput);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void PostUpdateEverything(Action orig)
		{
			if (!Recorder.Hot) {
				orig();
				return;
			}
			int mark = Recorder.Enter(BenchPhases.PostUpdateEverything, HookId.PostUpdateEverything);
			try {
				orig();
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DoLightTiles(On_Main.orig_DoLightTiles orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Lighting, HookId.DoLightTiles);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void LightTiles(On_Lighting.orig_LightTiles orig, int firstX, int lastX, int firstY, int lastY)
		{
			if (!Recorder.Hot) {
				orig(firstX, lastX, firstY, lastY);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Lighting, HookId.LightTiles);
			try {
				orig(firstX, lastX, firstY, lastY);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void RenderTiles(On_Main.orig_RenderTiles orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.TileCache, HookId.RenderTiles);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void SectionTileFrame(On_WorldGen.orig_SectionTileFrame orig, int startX, int startY, int endX, int endY)
		{
			if (!Recorder.Hot) {
				orig(startX, startY, endX, endY);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.SectionFraming, HookId.SectionTileFrame);
			try {
				orig(startX, startY, endX, endY);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void RenderTiles2(On_Main.orig_RenderTiles2 orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.TileCache, HookId.RenderTiles2);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void RenderWalls(On_Main.orig_RenderWalls orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.TileCache, HookId.RenderWalls);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void RenderBlack(On_Main.orig_RenderBlack orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.TileCache, HookId.RenderBlack);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void RenderBackground(On_Main.orig_RenderBackground orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.TileCache, HookId.RenderBackground);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void RenderWater(On_Main.orig_RenderWater orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.TileCache, HookId.RenderWater);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawNPCs(On_Main.orig_DrawNPCs orig, Main self, bool behindTiles)
		{
			if (!Recorder.Hot) {
				orig(self, behindTiles);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawNpcs, HookId.DrawNPCs);
			try {
				orig(self, behindTiles);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawCachedNPCs(On_Main.orig_DrawCachedNPCs orig, Main self, List<int> npcCache, bool behindTiles)
		{
			if (!Recorder.Hot) {
				orig(self, npcCache, behindTiles);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawNpcs, HookId.DrawCachedNPCs);
			try {
				orig(self, npcCache, behindTiles);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawProjectiles(On_Main.orig_DrawProjectiles orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawProjectiles, HookId.DrawProjectiles);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawCachedProjs(On_Main.orig_DrawCachedProjs orig, Main self, List<int> projCache, bool startSpriteBatch)
		{
			if (!Recorder.Hot) {
				orig(self, projCache, startSpriteBatch);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawProjectiles, HookId.DrawCachedProjs);
			try {
				orig(self, projCache, startSpriteBatch);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawSuperSpecialProjectiles(On_Main.orig_DrawSuperSpecialProjectiles orig, Main self, List<int> projCache, bool startSpriteBatch)
		{
			if (!Recorder.Hot) {
				orig(self, projCache, startSpriteBatch);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawProjectiles, HookId.DrawSuperSpecialProjectiles);
			try {
				orig(self, projCache, startSpriteBatch);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawPlayers(On_LegacyPlayerRenderer.orig_DrawPlayers orig, LegacyPlayerRenderer self, Camera camera, IEnumerable<Player> players)
		{
			if (!Recorder.Hot) {
				orig(self, camera, players);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawPlayers, HookId.DrawPlayers);
			try {
				orig(self, camera, players);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawDust(On_Main.orig_DrawDust orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawDusts, HookId.DrawDust);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawGore(On_Main.orig_DrawGore orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawGores, HookId.DrawGore);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawBackGore(On_Main.orig_DrawBackGore orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawGores, HookId.DrawBackGore);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawInterface(On_Main.orig_DrawInterface orig, Main self, GameTime gameTime)
		{
			if (!Recorder.Hot) {
				orig(self, gameTime);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Interface, HookId.DrawInterface);
			try {
				orig(self, gameTime);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void CheckMonoliths(On_Main.orig_CheckMonoliths orig)
		{
			if (!Recorder.Hot) {
				orig();
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Monoliths, HookId.CheckMonoliths);
			try {
				orig();
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void EndCapture(On_FilterManager.orig_EndCapture orig, FilterManager self, RenderTarget2D finalTexture, RenderTarget2D screenTarget1, RenderTarget2D screenTarget2, Color clearColor)
		{
			if (!Recorder.Hot) {
				orig(self, finalTexture, screenTarget1, screenTarget2, clearColor);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Filters, HookId.EndCapture);
			try {
				orig(self, finalTexture, screenTarget1, screenTarget2, clearColor);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawBG(On_Main.orig_DrawBG orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Background, HookId.DrawBG);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawBackground(On_Main.orig_DrawBackground orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Background, HookId.DrawBackground);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawBackgroundBlackFill(On_Main.orig_DrawBackgroundBlackFill orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Background, HookId.DrawBackgroundBlackFill);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void WallsTilesNPCs(On_Main.orig_DoDraw_WallsTilesNPCs orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.WallsTiles, HookId.WallsTilesNPCs);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawWaters(On_Main.orig_DrawWaters orig, Main self, bool isBackground)
		{
			if (!Recorder.Hot) {
				orig(self, isBackground);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Water, HookId.DrawWaters);
			try {
				orig(self, isBackground);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawItems(On_Main.orig_DrawItems orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.DrawItems, HookId.DrawItems);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawRain(On_Main.orig_DrawRain orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Rain, HookId.DrawRain);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawMap(On_Main.orig_DrawMap orig, Main self, GameTime gameTime)
		{
			if (!Recorder.Hot) {
				orig(self, gameTime);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Map, HookId.DrawMap);
			try {
				orig(self, gameTime);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawToMap(On_Main.orig_DrawToMap orig, Main self)
		{
			if (!Recorder.Hot) {
				orig(self);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Map, HookId.DrawToMap);
			try {
				orig(self);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void DrawToMapSection(On_Main.orig_DrawToMap_Section orig, Main self, int secX, int secY)
		{
			if (!Recorder.Hot) {
				orig(self, secX, secY);
				return;
			}
			int mark = Recorder.Enter(BenchPhases.Map, HookId.DrawToMapSection);
			try {
				orig(self, secX, secY);
			}
			finally {
				Recorder.Exit(mark);
			}
		}

		private static void PostDrawTiles(Action orig)
		{
			if (!Recorder.Hot) {
				orig();
				return;
			}
			int mark = Recorder.Enter(BenchPhases.PostDrawTiles, HookId.PostDrawTiles);
			try {
				orig();
			}
			finally {
				Recorder.Exit(mark);
			}
		}
	}
}
