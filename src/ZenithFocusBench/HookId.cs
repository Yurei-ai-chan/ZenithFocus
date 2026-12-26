using System.Collections.Generic;
using ZenithFocus.Shared;

namespace ZenithFocusBench
{
	/// <summary>One entry per hooked function, so a function that is never reached shows up even when others share its phase.</summary>
	internal static class HookId
	{
		public const int Tick = 0;
		public const int DoUpdate = 1;
		public const int DoDraw = 2;
		public const int EndDraw = 3;
		public const int ConsumeMainThreadActions = 4;
		public const int TransferCompletedAssets = 5;
		public const int UpdateAudio = 6;
		public const int UpdateUIStates = 7;
		public const int HandleInput = 8;
		public const int PostUpdateEverything = 9;
		public const int DoLightTiles = 10;
		public const int LightTiles = 11;
		public const int RenderTiles = 12;
		public const int RenderTiles2 = 13;
		public const int RenderWalls = 14;
		public const int RenderBlack = 15;
		public const int RenderBackground = 16;
		public const int RenderWater = 17;
		public const int DrawNPCs = 18;
		public const int DrawCachedNPCs = 19;
		public const int DrawProjectiles = 20;
		public const int DrawCachedProjs = 21;
		public const int DrawSuperSpecialProjectiles = 22;
		public const int DrawPlayers = 23;
		public const int DrawDust = 24;
		public const int DrawGore = 25;
		public const int DrawBackGore = 26;
		public const int DrawInterface = 27;
		public const int CheckMonoliths = 28;
		public const int EndCapture = 29;
		public const int DrawBG = 30;
		public const int DrawBackground = 31;
		public const int DrawBackgroundBlackFill = 32;
		public const int WallsTilesNPCs = 33;
		public const int DrawWaters = 34;
		public const int DrawItems = 35;
		public const int DrawRain = 36;
		public const int DrawMap = 37;
		public const int DrawToMap = 38;
		public const int DrawToMapSection = 39;
		public const int PostDrawTiles = 40;
		public const int SectionTileFrame = 41;
		public const int Count = 42;

		public static List<HookStatus> CreateTable()
		{
			var table = new HookStatus[Count];
			void Add(int id, string target, int phase, bool always = false) =>
				table[id] = new HookStatus { Target = target, Phase = phase < 0 ? "" : BenchPhases.All[phase].Id, ExpectedInWorld = always, Error = "not attempted" };

			Add(Tick, "Game.Tick", -1, true);
			Add(DoUpdate, "Main.DoUpdate", BenchPhases.UpdateOther, true);
			Add(DoDraw, "Main.DoDraw", BenchPhases.DrawOther, true);
			Add(EndDraw, "Game.EndDraw", BenchPhases.Present, true);
			Add(ConsumeMainThreadActions, "Main.ConsumeAllMainThreadActions", BenchPhases.MainThreadActions, true);
			Add(TransferCompletedAssets, "ModContent.TransferCompletedAssets", BenchPhases.AssetTransfer, true);
			Add(UpdateAudio, "Main.UpdateAudio", BenchPhases.Audio, true);
			Add(UpdateUIStates, "Main.UpdateUIStates", BenchPhases.InputUi, true);
			Add(HandleInput, "Main.DoUpdate_HandleInput", BenchPhases.InputUi, true);
			Add(PostUpdateEverything, "SystemLoader.PostUpdateEverything", BenchPhases.PostUpdateEverything, true);
			Add(DoLightTiles, "Main.DoLightTiles", BenchPhases.Lighting, true);
			Add(LightTiles, "Lighting.LightTiles", BenchPhases.Lighting);
			// These six only run while the game draws tiles through cached canvases.
			Add(RenderTiles, "Main.RenderTiles", BenchPhases.TileCache);
			Add(RenderTiles2, "Main.RenderTiles2", BenchPhases.TileCache);
			Add(RenderWalls, "Main.RenderWalls", BenchPhases.TileCache);
			Add(RenderBlack, "Main.RenderBlack", BenchPhases.TileCache);
			Add(RenderBackground, "Main.RenderBackground", BenchPhases.TileCache);
			Add(RenderWater, "Main.RenderWater", BenchPhases.TileCache);
			Add(DrawNPCs, "Main.DrawNPCs", BenchPhases.DrawNpcs, true);
			Add(DrawCachedNPCs, "Main.DrawCachedNPCs", BenchPhases.DrawNpcs);
			Add(DrawProjectiles, "Main.DrawProjectiles", BenchPhases.DrawProjectiles, true);
			Add(DrawCachedProjs, "Main.DrawCachedProjs", BenchPhases.DrawProjectiles);
			Add(DrawSuperSpecialProjectiles, "Main.DrawSuperSpecialProjectiles", BenchPhases.DrawProjectiles);
			Add(DrawPlayers, "LegacyPlayerRenderer.DrawPlayers", BenchPhases.DrawPlayers, true);
			Add(DrawDust, "Main.DrawDust", BenchPhases.DrawDusts, true);
			Add(DrawGore, "Main.DrawGore", BenchPhases.DrawGores, true);
			Add(DrawBackGore, "Main.DrawBackGore", BenchPhases.DrawGores);
			Add(DrawInterface, "Main.DrawInterface", BenchPhases.Interface, true);
			Add(CheckMonoliths, "Main.CheckMonoliths", BenchPhases.Monoliths, true);
			Add(EndCapture, "FilterManager.EndCapture", BenchPhases.Filters);
			Add(DrawBG, "Main.DrawBG", BenchPhases.Background);
			Add(DrawBackground, "Main.DrawBackground", BenchPhases.Background);
			Add(DrawBackgroundBlackFill, "Main.DrawBackgroundBlackFill", BenchPhases.Background);
			Add(WallsTilesNPCs, "Main.DoDraw_WallsTilesNPCs", BenchPhases.WallsTiles, true);
			Add(DrawWaters, "Main.DrawWaters", BenchPhases.Water);
			Add(DrawItems, "Main.DrawItems", BenchPhases.DrawItems);
			Add(DrawRain, "Main.DrawRain", BenchPhases.Rain);
			Add(DrawMap, "Main.DrawMap", BenchPhases.Map);
			Add(DrawToMap, "Main.DrawToMap", BenchPhases.Map);
			Add(DrawToMapSection, "Main.DrawToMap_Section", BenchPhases.Map);
			Add(PostDrawTiles, "SystemLoader.PostDrawTiles", BenchPhases.PostDrawTiles);
			// Runs once for every 200 x 150 tile section, when it is first drawn after entering a world.
			Add(SectionTileFrame, "WorldGen.SectionTileFrame", BenchPhases.SectionFraming);
			return new List<HookStatus>(table);
		}
	}
}
