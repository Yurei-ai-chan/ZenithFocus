using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ZenithFocus.Shared
{
	/// <summary>The human readable result. Always Traditional Chinese: tModLoader has no culture for it, so it cannot come from the localization files.</summary>
	public static class SummaryText
	{
		public const double UnattributedLimit = 0.05;
		/// <summary>Fewer normal frames than this make the difference a rough hint only.</summary>
		public const int FewNormalFrames = 60;
		public const int ManyJitMethods = 1000;
		public const double ManyJitMainShare = 0.01;
		public const int TypesShown = 15;

		private static readonly CultureInfo C = CultureInfo.InvariantCulture;

		public static string Write(SessionInfo info, FrameReport r, PhaseDef[] phases, double frequency)
		{
			var s = new StringBuilder(8192);
			s.Append("# 錄製摘要：").Append(info.Scene);
			if (info.Label.Length > 0)
				s.Append("／").Append(info.Label);
			s.Append("\n\n");
			if (info.Detailed)
				s.Append("> **這是「詳細取樣」錄製，量測本身就有負擔。不可以和一般錄製互相比較。**\n\n");
			s.Append("- 開始時間：").Append(info.StartedAt.ToString("yyyy-MM-dd HH:mm:ss", C)).Append('\n');
			s.Append("- 分析長度：").Append(F1(r.Seconds)).Append(" 秒，").Append(r.Frames).Append(" 幀（總共錄到 ").Append(r.TotalFrames).Append(" 幀；暫停與選單不列入分析）\n");
			s.Append("- 結束原因：").Append(info.EndReason).Append('\n');
			s.Append("- 遊戲：Terraria ").Append(info.GameVersion).Append("，tModLoader ").Append(info.LoaderVersion).Append("，啟用 ").Append(info.Mods.Count).Append(" 個模組\n");
			s.Append("- 電腦：").Append(info.Cpu).Append("；").Append(info.Gpu).Append("；").Append(F1(info.MemoryBytes / 1073741824.0)).Append(" GB 記憶體\n");
			s.Append("- 畫面：").Append(info.BackBufferWidth).Append('×').Append(info.BackBufferHeight).Append("，螢幕 ").Append(info.RefreshRate)
				.Append(" Hz，Frame Skip ").Append(info.FrameSkip).Append("，垂直同步").Append(info.VSync ? "開" : "關")
				.Append("，畫質 ").Append(info.QualitySetting).Append("，光照 ").Append(info.LightingMode).Append('\n');
			s.Append("- 數量最大值：敵怪與 NPC ").Append(r.MaxNpcs).Append("、彈幕 ").Append(r.MaxProjectiles).Append("、粒子 ").Append(r.MaxDusts)
				.Append("、碎塊 ").Append(r.MaxGores).Append("、掉落物 ").Append(r.MaxItems)
				.Append("；預估 AI 呼叫平均 ").Append(F0(r.MeanAiCalls)).Append("、最多 ").Append(r.MaxAiCalls).Append("\n\n");

			if (r.Frames == 0) {
				s.Append("**沒有可以分析的幀**：整段錄製都在暫停或選單中。\n\n");
				Warnings(s, info, r, phases, frequency);
				return s.ToString();
			}

			Speed(s, r);
			BadFrames(s, r, phases);
			Shares(s, r, phases);
			Overlaps(s, r);
			if (info.Detail != null)
				Detail(s, info.Detail, frequency);
			Warnings(s, info, r, phases, frequency);
			Patches(s, info);
			return s.ToString();
		}

		private static void Speed(StringBuilder s, FrameReport r)
		{
			s.Append("## 1. 遊戲速度與忙碌時間\n\n");
			s.Append("**遊戲速度 ").Append(Percent(r.GameSpeed)).Append("**（跑了 ").Append(r.Updates).Append(" 次更新，照每秒 60 次應有 ").Append(F0(r.ExpectedUpdates)).Append(" 次）\n\n");
			s.Append("| 每幀 | 中位數 | p99 | 最差 1% 平均 | 最大 |\n|---|---:|---:|---:|---:|\n");
			s.Append("| 忙碌時間（ms） | ").Append(F2(r.BusyMedian)).Append(" | ").Append(F2(r.BusyP99)).Append(" | ").Append(F2(r.BusyWorst1)).Append(" | ").Append(F2(r.BusyMax)).Append(" |\n");
			s.Append("| 幀間隔（ms） | ").Append(F2(r.IntervalMedian)).Append(" | ").Append(F2(r.IntervalP99)).Append(" | ").Append(F2(r.IntervalWorst1)).Append(" | |\n\n");
			s.Append("忙碌時間＝更新＋繪製，不含等待畫面送出。\n");
			if (r.FramesWithoutUpdate > r.Frames / 20)
				s.Append("有 ").Append(Percent((double)r.FramesWithoutUpdate / r.Frames)).Append(" 的幀只有繪製、沒有跑遊戲更新（螢幕更新率高於 60 Hz 時的正常現象），所以中位數會偏低。\n");
			s.Append('\n');
		}

		private static void BadFrames(StringBuilder s, FrameReport r, PhaseDef[] phases)
		{
			s.Append("## 2. 壞幀的時間花在哪\n\n");
			s.Append("壞幀＝忙碌時間超過 ").Append(F2(r.BadLimitMs)).Append(" ms。這次有 **").Append(r.BadFrames).Append(" 幀（").Append(Percent((double)r.BadFrames / r.Frames)).Append("）**");
			if (r.BadFrames > 0)
				s.Append("，平均忙碌 ").Append(F2(r.BadBusyMean)).Append(" ms");
			s.Append("。\n\n");

			if (r.BadFrames == 0)
				s.Append("沒有壞幀，下表是全部幀的平均，依大小排序。\n\n");
			else if (!r.HasDelta)
				s.Append("**沒有正常幀可以比較**，差值沒有意義，下表只列絕對值，依大小排序。\n\n");
			else {
				s.Append("「多出來」＝壞幀平均減正常幀平均，依多出來的時間排序。正常幀＝沒超時而且有跑更新的幀，共 ").Append(r.NormalFrames).Append(" 幀。\n");
				if (r.NormalFrames < FewNormalFrames)
					s.Append("**正常幀很少，差值只能參考。**\n");
				s.Append('\n');
			}

			PhaseTable(s, r, phases, FrameAnalyzer.OrderByImpact(r, phases, outsideRoots: false), withShare: true);
			s.Append("\n忙碌時間以外的部分：\n\n");
			PhaseTable(s, r, phases, FrameAnalyzer.OrderByImpact(r, phases, outsideRoots: true), withShare: false);
			s.Append("\n每個階段都是自身時間，內層階段已扣除，所以可以直接相加。標「＊」的是規格以外加量的階段。\n");
			s.Append("更新各階段的界線靠模組掛鉤劃分，其他模組的同名掛鉤可能算進前後相鄰的階段。\n\n");
			s.Append("沒有歸類的時間（兩個「其他」＋根階段之外）是").Append(r.BadFrames > 0 ? "壞幀" : "全部幀").Append("忙碌時間的 **").Append(Percent(r.UnattributedShare)).Append("**，")
				.Append(r.UnattributedShare <= UnattributedLimit ? "在 5% 以內。\n" : r.BadFrames > 0 ? "超過 5%，需要再加細分的階段才看得出原因。\n" : "超過 5%；沒有壞幀時總時間很短，這很正常。\n");
			if (r.SlowOutsideFrames > 0)
				s.Append("另外有 ").Append(r.SlowOutsideFrames).Append(" 幀的忙碌時間沒超時，加上根階段之外的工作才超時。\n");
			s.Append('\n');
		}

		private static void PhaseTable(StringBuilder s, FrameReport r, PhaseDef[] phases, int[] order, bool withShare)
		{
			bool bad = r.BadFrames > 0;
			s.Append("| 階段 | ").Append(bad ? "壞幀" : "平均").Append("（ms） |");
			if (withShare)
				s.Append(" 占忙碌 |");
			if (r.HasDelta)
				s.Append(" 正常幀（ms） | 多出來（ms） |");
			s.Append("\n|---|---:|");
			if (withShare)
				s.Append("---:|");
			if (r.HasDelta)
				s.Append("---:|---:|");
			s.Append('\n');
			double busy = bad ? r.BadBusyMean : r.BusyMean;
			foreach (int p in order) {
				PhaseStat stat = r.Phases[p];
				double value = bad ? stat.BadMs : stat.AllMs;
				s.Append("| ").Append(phases[p].Label);
				if (phases[p].IsExtra)
					s.Append("＊");
				s.Append(" | ").Append(F2(value)).Append(" |");
				if (withShare)
					s.Append(' ').Append(busy > 0 ? Percent(value / busy) : "—").Append(" |");
				if (r.HasDelta)
					s.Append(' ').Append(F2(stat.NormalMs)).Append(" | ").Append(Signed(stat.DeltaMs)).Append(" |");
				s.Append('\n');
			}
		}

		private static void Shares(StringBuilder s, FrameReport r, PhaseDef[] phases)
		{
			s.Append("## 3. 更新與繪製\n\n");
			s.Append("| | 更新（ms） | 繪製（ms） | 更新占比 | 繪製占比 |\n|---|---:|---:|---:|---:|\n");
			ShareRow(s, "全部幀", r.UpdateMean, r.DrawMean);
			if (r.BadFrames > 0)
				ShareRow(s, "壞幀", r.UpdateBad, r.DrawBad);
			s.Append("\n- 主執行緒忙碌（更新＋繪製占實際時間）：").Append(Percent(r.BusyShare)).Append('\n');
			if (r.MainCpuShare >= 0) {
				s.Append("- 主執行緒 CPU 時間占實際時間：").Append(Percent(r.MainCpuShare)).Append("。比忙碌低很多，代表有一部分時間在等待而不是計算；比忙碌高，代表忙碌時間以外也在計算，例如送出畫面。\n");
			}
			if (r.ProcessCpuCores >= 0)
				s.Append("- 整個遊戲用掉約 ").Append(F2(r.ProcessCpuCores)).Append(" 顆核心，工作集最多 ").Append(F0(r.WorkingSetMaxBytes / 1048576.0)).Append(" MB\n");
			for (int p = 0; p < phases.Length; p++)
				if (phases[p].Id == "present")
					s.Append("- 送出畫面平均 ").Append(F2(r.Phases[p].AllMs)).Append(" ms。垂直同步開著時這裡包含等螢幕的時間；關著卻很長，代表顯示卡來不及畫。\n");
			s.Append('\n');
		}

		private static void ShareRow(StringBuilder s, string name, double update, double draw)
		{
			double sum = update + draw;
			s.Append("| ").Append(name).Append(" | ").Append(F2(update)).Append(" | ").Append(F2(draw)).Append(" | ")
				.Append(sum > 0 ? Percent(update / sum) : "—").Append(" | ").Append(sum > 0 ? Percent(draw / sum) : "—").Append(" |\n");
		}

		private static void Overlaps(StringBuilder s, FrameReport r)
		{
			s.Append("## 4. 記憶體回收、編譯、載入和壞幀的重疊\n\n");
			s.Append("| 項目 | 壞幀中發生 | 正常幀中發生 | 壞幀平均（ms） | 正常幀平均（ms） |\n|---|---:|---:|---:|---:|\n");
			OverlapRow(s, "記憶體回收暫停（GC）", r.Gc, r);
			OverlapRow(s, "主執行緒編譯（JIT）", r.Jit, r);
			OverlapRow(s, "阻塞載入素材", r.BlockingLoads, r);
			s.Append("\n兩邊比例差不多時，代表只是剛好同時發生，不是壞幀的原因。\n");
			s.Append("編譯只計主執行緒單幀 0.1 ms 以上的幀。阻塞載入的次數完整，**毫秒是下限**：在主執行緒上直接載完的素材只計得到次數。\n\n");
			s.Append("- 回收：第 0／1／2 代 ").Append(r.Gc0).Append("／").Append(r.Gc1).Append("／").Append(r.Gc2).Append(" 次（高一代的回收也會計入低一代），共暫停 ").Append(F1(r.GcPauseMs)).Append(" ms\n");
			s.Append("- 記憶體配置：主執行緒每幀 ").Append(F1(r.AllocMain / 1024.0 / r.Frames)).Append(" KB，全部執行緒每幀 ").Append(F1(r.AllocAll / 1024.0 / r.Frames)).Append(" KB\n");
			s.Append("- 編譯：").Append(r.JitMethods).Append(" 個函式，共 ").Append(F1(r.JitMs)).Append(" ms，其中主執行緒 ").Append(F1(r.JitMainMs)).Append(" ms\n");
			s.Append("- 阻塞載入：").Append(r.BlockingLoadCount).Append(" 次，至少 ").Append(F1(r.BlockingLoadMs)).Append(" ms\n");
			s.Append("- 鎖爭用：").Append(r.LockContentions).Append(" 次（全部執行緒）\n\n");
		}

		private static void OverlapRow(StringBuilder s, string name, OverlapStat o, FrameReport r)
		{
			s.Append("| ").Append(name).Append(" | ").Append(Part(o.BadFrames, r.BadFrames)).Append(" | ").Append(Part(o.NormalFrames, r.NormalFrames))
				.Append(" | ").Append(r.BadFrames > 0 ? F3(o.BadMeanMs) : "—").Append(" | ").Append(r.NormalFrames > 0 ? F3(o.NormalMeanMs) : "—").Append(" |\n");
		}

		private static void Detail(StringBuilder s, DetailResult d, double frequency)
		{
			s.Append("## 詳細取樣\n\n");
			s.Append("每 ").Append(d.SampleEvery).Append(" 個更新取樣 1 個（一幀連續補跑多次更新時，那一幀的更新全部取樣），共取樣 ").Append(d.SampledUpdates).Append(" 個更新。\n");
			if (d.SampledUpdates == 0) {
				s.Append("沒有取樣到任何更新。\n\n");
				return;
			}
			s.Append("下表是每個取樣更新的平均。「扣除後」減掉了掛鉤本身的成本（每次呼叫約 ").Append(F0(d.Cost.Full)).Append(" ns）。\n\n");
			s.Append("| 項目 | 呼叫次數 | 量到（ms） | 扣除後（ms） |\n|---|---:|---:|---:|\n");
			DetailRows(s, "彈幕", "ProjectileLoader.ProjectileAI", d.Projectiles, d, frequency);
			DetailRows(s, "NPC", "NPCLoader.NPCAI", d.Npcs, d, frequency);
			DetailRow(s, "彈幕傷害判定 `Projectile.Damage`", d.ProjectileDamage.Calls, DetailResult.RawMs(d.ProjectileDamage, frequency),
				DetailResult.CorrectedMs(d.ProjectileDamage, 0, d.CanHitCalls, d.Cost, frequency), d);
			s.Append("| 能不能打中檢查 `CombinedHooks.CanHitNPCWithProj` | ").Append(F1((double)d.CanHitCalls / d.SampledUpdates)).Append(" | — | — |\n");
			if (d.SampledDraws > 0) {
				DrawRow(s, "NPC 繪製 `Main.DrawNPCDirect`", d.NpcDraw, d, frequency);
				DrawRow(s, "彈幕繪製 `Main.DrawProj_Inner`", d.ProjectileDraw, d, frequency);
			}
			s.Append("\n繪製只量取樣更新之後的第一次，共 ").Append(d.SampledDraws).Append(" 次，表中是每次繪製的平均。\n");
			s.Append("呼叫次數核對（量到 ÷ 由實體狀態推算）：彈幕 ").Append(Ratio(d.Projectiles)).Append("，NPC ").Append(Ratio(d.Npcs)).Append("。\n");
			s.Append("更新途中生成或消失的彈幕會讓比例稍微偏離 100%；明顯偏低代表有漏掛。\n\n");
			if (d.Types != null)
				Types(s, d, frequency);
		}

		private static void Types(StringBuilder s, DetailResult d, double frequency)
		{
			s.Append("### 最貴的類型\n\n");
			if (d.Types.Count == 0) {
				s.Append("取樣期間沒有任何 NPC 或彈幕。\n\n");
				return;
			}
			List<TypeRow> ranked = TypeTable.Rank(d, frequency);
			int shown = Math.Min(TypesShown, ranked.Count);
			s.Append("共出現 ").Append(ranked.Count).Append(" 種，這裡列前 ").Append(shown).Append(" 名，完整清單在 `types.csv`。時間是同類型全部加起來、每次更新的平均（ms），已扣除量測成本；一次更新配一次繪製。\n\n");
			s.Append("| 類型 | 種類 | 平均數量 | 合計 | AI | 其中模組的 `AI` | 其中原版與前後掛鉤 | 傷害判定 | 繪製 |\n|---|---|---:|---:|---:|---:|---:|---:|---:|\n");
			for (int i = 0; i < shown; i++) {
				TypeRow row = ranked[i];
				TypeFigures f = TypeTable.Figures(row, d, frequency);
				s.Append("| ").Append(Cell(row.FullName)).Append(" | ").Append(row.IsNpc ? "NPC" : "彈幕").Append(" | ").Append(F1(f.Present)).Append(" | **").Append(F3(f.TotalMs))
					.Append("** | ").Append(F3(f.AiMs)).Append(" | ").Append(F3(f.ModAiMs)).Append(" | ").Append(F3(f.OtherAiMs)).Append(" | ")
					.Append(row.IsNpc ? "—" : F3(f.DamageMs)).Append(" | ").Append(F3(f.DrawMs)).Append(" |\n");
			}
			s.Append("\n- 時間包含這個實體呼叫到的所有東西：生成彈幕、粒子、音效，還有其他模組掛在它身上的全域掛鉤。所以這是「這個實體花的」，不等於「這個模組寫得慢」。\n");
			s.Append("- AI 裡面做的傷害判定兩欄都看得到，「合計」只算一次。\n");
			s.Append("- 繪製是把圖排進批次的時間。批次送到顯示卡的時間，以及少數直接畫在外層的東西（例如原版的鎖鏈），不會算到類型上。\n\n");

			s.Append("### 依模組合計\n\n| 模組 | NPC（ms） | 彈幕（ms） | 合計（ms） |\n|---|---:|---:|---:|\n");
			foreach (ModTotal total in TypeTable.ByMod(d, frequency))
				s.Append("| ").Append(total.Mod == TypeRow.Vanilla ? "原版" : Cell(total.Mod)).Append(" | ").Append(F3(total.NpcMs)).Append(" | ").Append(F3(total.ProjectileMs))
					.Append(" | ").Append(F3(total.TotalMs)).Append(" |\n");
			s.Append('\n');
		}

		// Names come from mods; a bar or a line break would tear the table apart.
		private static string Cell(string text) => text.Replace("|", "\\|").Replace('\r', ' ').Replace('\n', ' ');

		private static void DrawRow(StringBuilder s, string name, DetailProbe probe, DetailResult d, double frequency)
		{
			s.Append("| ").Append(name).Append(" | ").Append(F1((double)probe.Calls / d.SampledDraws)).Append(" | ").Append(F3(DetailResult.RawMs(probe, frequency) / d.SampledDraws))
				.Append(" | ").Append(F3(DetailResult.CorrectedMs(probe, 0, 0, d.Cost, frequency) / d.SampledDraws)).Append(" |\n");
		}

		private static void DetailRows(StringBuilder s, string kind, string function, DetailGroup g, DetailResult d, double frequency)
		{
			DetailRow(s, kind + " AI 總計 `" + function + "`", g.Outer.Calls, DetailResult.RawMs(g.Outer, frequency), DetailResult.OuterMs(g, d.Cost, frequency), d);
			DetailRow(s, "├ `PreAI`", g.PreAI.Calls, DetailResult.RawMs(g.PreAI, frequency), DetailResult.CorrectedMs(g.PreAI, 0, 0, d.Cost, frequency), d);
			DetailRow(s, "├ 原版巨型函式（含往下呼叫）", g.PreAITrue, DetailResult.GiantRawMs(g, frequency), DetailResult.GiantMs(g, d.Cost, frequency), d);
			DetailRow(s, "├ `AI`", g.AI.Calls, DetailResult.RawMs(g.AI, frequency), DetailResult.CorrectedMs(g.AI, 0, 0, d.Cost, frequency), d);
			DetailRow(s, "└ `PostAI`", g.PostAI.Calls, DetailResult.RawMs(g.PostAI, frequency), DetailResult.CorrectedMs(g.PostAI, 0, 0, d.Cost, frequency), d);
		}

		private static void DetailRow(StringBuilder s, string name, long calls, double raw, double corrected, DetailResult d)
		{
			s.Append("| ").Append(name).Append(" | ").Append(F1((double)calls / d.SampledUpdates)).Append(" | ").Append(F3(raw / d.SampledUpdates))
				.Append(" | ").Append(F3(corrected / d.SampledUpdates)).Append(" |\n");
		}

		public static List<string> BuildWarnings(SessionInfo info, FrameReport r, PhaseDef[] phases)
		{
			var list = new List<string>();
			if (info.TestMods?.LoadGlobals > 0)
				list.Add("測試模組 ZenithFocusLoad 註冊了 " + info.TestMods.LoadGlobals + " 個空的全域類別，其中幾個在每次命中檢查都會被呼叫。平常玩的時候沒有這些，hit-filter 的效果會被高估。");
			if (info.QualityAuto)
				list.Add("畫質設定是「自動」，遊戲會隨負載改變畫質，和其他錄製比較時不公平。建議固定畫質再錄。");
			if (r.UnfocusedFrames > 0)
				list.Add("有 " + r.UnfocusedFrames + " 幀視窗不在最上層，這時遊戲的節奏不同，結果可能失真。");
			if (r.JitMethods >= ManyJitMethods || (r.BusyMean > 0 && r.JitMainMs > ManyJitMainShare * r.BusyMean * r.Frames))
				list.Add("錄製中有大量新編譯（" + r.JitMethods + " 個函式，主執行緒 " + F1(r.JitMainMs) + " ms）。通常是剛進遊戲或第一次遇到的內容，建議同樣的戰鬥再錄一次。");
			if (info.Truncated)
				list.Add("錄製到達上限而自動停止，後面的內容沒有錄到。");
			if (r.Mismatches > 0)
				list.Add("階段配對錯亂 " + r.Mismatches + " 次，通常是遊戲或模組中途丟出例外。發生的那幾幀，階段時間可能算到別的階段。");
			if (info.FrameRateMods.Count > 0)
				list.Add("有會改變畫面更新方式的模組：" + string.Join("、", info.FrameRateMods) + "。幀數和遊戲速度的意義可能不同。");
			if (r.FixedStepFrames > 0 && r.FixedStepFrames < r.Frames)
				list.Add("錄製中遊戲切換過固定步進（Frame Skip 改變或視窗失焦），前後的節奏不同。");
			if (r.BadFrames > 0 && r.UnattributedShare > UnattributedLimit)
				list.Add("沒有歸類的時間占 " + Percent(r.UnattributedShare) + "，超過 5%。");
			foreach (HookStatus hook in info.Hooks) {
				if (!hook.Installed)
					list.Add("量測點 `" + hook.Target + "` 沒有裝上，它的時間會算到外層階段。");
				else if (hook.ExpectedInWorld && hook.Hits == 0 && r.Frames > 0)
					list.Add("量測點 `" + hook.Target + "` 整場沒有被呼叫，可能漏掛，它的時間會算到外層階段。");
			}
			if (info.RecorderAllocatedBytes > 0)
				list.Add("錄製程式自己配置了 " + info.RecorderAllocatedBytes + " bytes 記憶體，應該是 0。請回報。");
			if (info.Multiplayer != 0)
				list.Add("這是多人連線的錄製，部分工作在伺服器上，不可以和單人錄製比較。");
			if (r.Frames > 0 && r.Seconds < 10)
				list.Add("錄製不到 10 秒，最差 1% 和 p99 只由少數幾幀決定。");
			if (info.MainThreadSource == "busiest_thread")
				list.Add("認不出主執行緒，CPU 時間改用最忙的那條執行緒。");
			list.AddRange(info.Notes);
			return list;
		}

		/// <summary>What is wrong with the figures per type.</summary>
		public static List<string> BuildTypeWarnings(DetailResult d, double frequency)
		{
			var list = new List<string>();
			if (d?.Types == null)
				return list;
			foreach (string mismatch in TypeTable.Mismatches(d, frequency))
				list.Add("依類型的加總和總計對不上：" + mismatch + "。依類型的數字不可信。");
			if (d.SampledDraws == 0)
				return list;
			// A hook that a caller has compiled into itself is never reached, and nothing else would show it.
			if (d.NpcDraw.Calls == 0 && TypeTable.Sum(d.Types, npcs: true).Present > 0)
				list.Add("整場沒有量到任何 NPC 的繪製。如果 NPC 不是都在畫面外，就是漏掛了。");
			if (d.ProjectileDraw.Calls == 0 && TypeTable.Sum(d.Types, npcs: false).Present > 0)
				list.Add("整場沒有量到任何彈幕的繪製。如果彈幕不是都在畫面外或隱形，就是漏掛了。");
			return list;
		}

		private static void Warnings(StringBuilder s, SessionInfo info, FrameReport r, PhaseDef[] phases, double frequency)
		{
			s.Append("## 5. 警告\n\n");
			List<string> list = BuildWarnings(info, r, phases);
			list.AddRange(BuildTypeWarnings(info.Detail, frequency));
			if (list.Count == 0)
				s.Append("沒有。\n");
			foreach (string warning in list)
				s.Append("- ").Append(warning).Append('\n');
			s.Append('\n');
		}

		private static void Patches(StringBuilder s, SessionInfo info)
		{
			if (info.Patches.Count == 0)
				return;
			s.Append("## 附：AI 函式目前被誰改過\n\n| 函式 | 掛鉤 | 編輯內容（IL） |\n|---|---|---|\n");
			foreach (PatchOwners patch in info.Patches)
				s.Append("| `").Append(patch.Function).Append("` | ").Append(patch.Found ? Join(patch.Detours) : "找不到函式").Append(" | ").Append(patch.Found ? Join(patch.IlEdits) : "").Append(" |\n");
		}

		private static string Join(List<string> names) => names.Count == 0 ? "無" : string.Join("、", names);

		private static string Ratio(DetailGroup g) =>
			g.ExpectedCalls > 0 ? g.Outer.Calls + " ÷ " + g.ExpectedCalls + "＝" + Percent((double)g.Outer.Calls / g.ExpectedCalls) : "沒有可核對的對象";

		private static string Part(int part, int whole) => whole > 0 ? part + "／" + whole + "（" + Percent((double)part / whole) + "）" : "—";

		private static string F0(double v) => v.ToString("0", C);

		private static string F1(double v) => v.ToString("0.0", C);

		private static string F2(double v) => v.ToString("0.00", C);

		private static string F3(double v) => v.ToString("0.000", C);

		private static string Signed(double v) => v.ToString("+0.00;-0.00;0.00", C);

		private static string Percent(double v) => (v * 100).ToString("0.0", C) + "%";
	}
}
