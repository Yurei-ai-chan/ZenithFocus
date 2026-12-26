using ZenithFocus.Shared;

namespace ZenithFocusBench
{
	/// <summary>The phase table. The constants index <see cref="All"/>; keep both in the same order.</summary>
	public static class BenchPhases
	{
		public const int Outside = 0;
		public const int Wait = 1;
		public const int Present = 2;
		public const int MainThreadActions = 3;
		public const int AssetTransfer = 4;

		public const int UpdateOther = 5;
		public const int InputUi = 6;
		public const int Players = 7;
		public const int Npcs = 8;
		public const int Gores = 9;
		public const int Projectiles = 10;
		public const int Items = 11;
		public const int Dusts = 12;
		public const int Time = 13;
		public const int World = 14;
		public const int Invasions = 15;
		public const int PostUpdateEverything = 16;
		public const int Audio = 17;

		public const int DrawOther = 18;
		public const int Lighting = 19;
		public const int TileCache = 20;
		public const int DrawNpcs = 21;
		public const int DrawProjectiles = 22;
		public const int DrawPlayers = 23;
		public const int DrawDusts = 24;
		public const int DrawGores = 25;
		public const int Interface = 26;
		public const int Monoliths = 27;
		public const int Filters = 28;
		public const int Background = 29;
		public const int WallsTiles = 30;
		public const int Water = 31;
		public const int DrawItems = 32;
		public const int Rain = 33;
		public const int Map = 34;
		public const int PostDrawTiles = 35;
		public const int SectionFraming = 36;

		public const int Count = 37;

		public const int UpdateRoot = 0;
		public const int DrawRoot = 1;
		public const int RootCount = 2;

		public static readonly PhaseDef[] All = {
			new("outside", "根階段之外", PhaseGroup.Outside, remainder: true),
			new("wait", "等待下一個更新", PhaseGroup.Outside, idle: true, extra: true),
			new("present", "送出畫面", PhaseGroup.Outside, idle: true),
			new("main_thread_actions", "主執行緒待辦工作", PhaseGroup.Outside, extra: true),
			new("asset_transfer", "模組素材交件", PhaseGroup.Outside, extra: true),

			new("update_other", "更新：其他", PhaseGroup.Update, remainder: true),
			new("update_input_ui", "更新：輸入與介面", PhaseGroup.Update),
			new("update_players", "更新：玩家", PhaseGroup.Update),
			new("update_npcs", "更新：NPC", PhaseGroup.Update),
			new("update_gores", "更新：碎塊", PhaseGroup.Update),
			new("update_projectiles", "更新：彈幕", PhaseGroup.Update),
			new("update_items", "更新：物品", PhaseGroup.Update),
			new("update_dusts", "更新：粒子", PhaseGroup.Update),
			new("update_time", "更新：時間", PhaseGroup.Update),
			new("update_world", "更新：世界", PhaseGroup.Update),
			new("update_invasions", "更新：入侵", PhaseGroup.Update),
			new("post_update_everything", "更新：PostUpdateEverything", PhaseGroup.Update),
			new("update_audio", "更新：音效", PhaseGroup.Update),

			new("draw_other", "繪製：其他", PhaseGroup.Draw, remainder: true),
			new("lighting", "繪製：光照", PhaseGroup.Draw),
			new("tile_cache", "繪製：圖磚快取重畫", PhaseGroup.Draw),
			new("draw_npcs", "繪製：NPC", PhaseGroup.Draw),
			new("draw_projectiles", "繪製：彈幕", PhaseGroup.Draw),
			new("draw_players", "繪製：玩家", PhaseGroup.Draw),
			new("draw_dusts", "繪製：粒子", PhaseGroup.Draw),
			new("draw_gores", "繪製：碎塊", PhaseGroup.Draw),
			new("draw_interface", "繪製：介面", PhaseGroup.Draw),
			new("draw_monoliths", "繪製：模組預備畫布", PhaseGroup.Draw),
			new("draw_filters", "繪製：濾鏡", PhaseGroup.Draw),
			new("draw_background", "繪製：背景", PhaseGroup.Draw, extra: true),
			new("draw_walls_tiles", "繪製：牆與圖磚（每幀部分）", PhaseGroup.Draw, extra: true),
			new("draw_water", "繪製：水", PhaseGroup.Draw, extra: true),
			new("draw_items", "繪製：掉落物", PhaseGroup.Draw, extra: true),
			new("draw_rain", "繪製：雨", PhaseGroup.Draw, extra: true),
			new("draw_map", "繪製：地圖", PhaseGroup.Draw, extra: true),
			new("post_draw_tiles", "繪製：模組 PostDrawTiles", PhaseGroup.Draw, extra: true),
			new("section_framing", "繪製：新區塊的圖磚重算", PhaseGroup.Draw, extra: true),
		};
	}
}
