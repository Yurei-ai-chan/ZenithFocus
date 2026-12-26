using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace BenchAnalyze
{
	/// <summary>The Markdown text. Conclusions first.</summary>
	internal static class Report
	{
		private const string FrameNote = "忙碌時間、壞幀比例和各階段**只算有跑遊戲更新的幀**。螢幕高於 60 Hz 時多出來的幀只有繪製，不影響遊戲速度，已排除。";

		public static string Repeat(Recording[] runs, string name)
		{
			var s = new StringBuilder();
			var checks = new Checks(runs, Array.Empty<Recording>());
			int pairs = Limits.PassPairs;
			s.Append("# 重複性：").Append(name).Append("\n\n## 結論\n\n");
			if (runs.Length < 2)
				s.Append("**只有 1 輪，看不出雜訊有多大。** 至少要 ").Append(Limits.MinRuns).Append(" 輪。\n");
			else {
				if (runs.Length < Limits.MinRuns)
					s.Append("**信心不足：只有 ").Append(runs.Length).Append(" 輪，雜訊估計不可靠。** 至少要 ").Append(Limits.MinRuns).Append(" 輪，下面的數字只供參考。\n\n");
				s.Append("**用 ").Append(pairs).Append(" 對來比較時，大約能分辨這麼小的差異：**\n\n");
				foreach (Metric metric in Metric.Main)
					s.Append("- ").Append(metric.Name).Append("：").Append(DetectableText(metric, runs, pairs)).Append('\n');
				var blind = new[] { Metric.P99, Metric.Worst1 }.Where(m => TooNoisy(m, runs, pairs)).Select(m => m.Name).ToArray();
				s.Append("\n過關門檻要看出 ").Append(Limits.ImprovePercent).Append("% 且 ").Append(Limits.ImproveMs).Append(" ms 的改善：")
					.Append(blind.Length == 0 ? "p99 和最差 1% 都看得出來。\n" : "**" + string.Join("、", blind) + " 的雜訊太大，要加長錄製或增加輪數。**\n");
				if (runs.Length >= Limits.MinRuns)
					s.Append("這是由 ").Append(runs.Length).Append(" 輪估計的，真正的雜訊最多可能是 ").Append(F1(Comparison.NoiseUpperFactor(runs.Length))).Append(" 倍。\n");
			}
			int launches = Launches.Of(runs, Array.Empty<Recording>())?.A.Length ?? 0;
			if (launches >= 2)
				s.Append("這些輪來自 ").Append(launches).Append(" 次啟動。同一次啟動裡的輪彼此相像，所以上面的數字偏樂觀，見「重開遊戲的差異」。\n");
			if (checks.Unfair.Count > 0)
				s.Append("\n**先看警告**：這幾輪的錄製條件不同，量到的不只是雜訊。\n");
			Warnings(s, checks);

			s.Append("\n## 每輪數值\n\n").Append(FrameNote).Append("\n\n");
			RunTable(s, runs);
			if (runs.Length >= 2) {
				SummaryRow(s, "平均", m => m.Format(m.Values(runs).Average()));
				SummaryRow(s, "標準差", m => m.Format(Comparison.Sd(m.Values(runs))));
				SummaryRow(s, "標準差（占平均）", m => Share(Comparison.Sd(m.Values(runs)), m.Values(runs).Average()));
				SummaryRow(s, pairs + " 對可分辨", m => DetectableText(m, runs, pairs));

				LaunchReport.WriteSpread(s, runs);
				s.Append("\n## 各階段：每輪之間變化最大的前 ").Append(Limits.TopPhases).Append(" 項\n\n| 階段 | 平均 | 標準差 | 標準差（占平均） |\n|---|---:|---:|---:|\n");
				foreach (Metric phase in PhaseMetrics(runs).OrderByDescending(p => Comparison.Sd(p.Values(runs))).Take(Limits.TopPhases)) {
					double mean = phase.Values(runs).Average(), sd = Comparison.Sd(phase.Values(runs));
					s.Append("| ").Append(phase.Name).Append(" | ").Append(phase.Format(mean)).Append(" | ").Append(phase.Format(sd)).Append(" | ").Append(Share(sd, mean)).Append(" |\n");
				}
			}
			s.Append("\n## 方法\n\n- 一輪錄製算一個樣本，不是一幀。\n- 「可分辨」＝真的有這麼大的差異時，").Append(pairs).Append(" 對配對 t 檢定有 80% 機率測得出來（p<").Append(Limits.Alpha).Append("）。\n");
			CheckLimits(s);
			return s.ToString();
		}

		public static string Compare(Recording[] a, Recording[] b, string nameA, string nameB)
		{
			var s = new StringBuilder();
			var checks = new Checks(a, b);
			Comparison[] main = Metric.Main.Select(m => m.Compare(a, b)).ToArray();
			double[] adjusted = Comparison.Holm(main.Select(c => c.P).ToArray());
			Verdict[] verdicts = main.Select((c, i) => c.Judge(adjusted[i], Metric.Main[i].HigherIsBetter)).ToArray();
			Launches launches = Launches.Of(a, b);
			PassCheck pass = PassCheck.Of(a, b, checks, launches);

			s.Append("# 比較：B（").Append(nameB).Append("）對 A（").Append(nameA).Append("）\n\n## 結論\n\n");
			Headline(s, a, b, launches, main, verdicts);
			if (checks.Unfair.Count > 0)
				s.Append("- **先看警告**：兩組的錄製條件不同，差距不一定來自最佳化。\n");
			s.Append("- 過關判斷：").Append(pass.Conclusion).Append('\n');
			Warnings(s, checks);

			s.Append("\n## 主要指標\n\n差值＝B 減 A。遊戲速度越高越好，其他越低越好。\n\n").Append(FrameNote)
				.Append("這種幀的比例：A 組平均 ").Append(DrawOnlyShare(a)).Append("，B 組平均 ").Append(DrawOnlyShare(b)).Append("。\n\n");
			s.Append("| 指標 | A 平均 | B 平均 | 差值 | 百分比 | 95% 信賴區間 | p | 校正後 p | 結論 |\n|---|---:|---:|---:|---:|---:|---:|---:|---|\n");
			bool nearly = false;
			for (int i = 0; i < main.Length; i++) {
				Metric m = Metric.Main[i];
				Comparison c = main[i];
				bool only = verdicts[i] == Verdict.Unclear && c.P < Limits.Alpha;
				nearly |= only;
				s.Append("| ").Append(m.Name).Append(" | ").Append(m.Format(c.MeanA)).Append(" | ").Append(m.Format(c.MeanB)).Append(" | ").Append(m.FormatDiff(c.Diff)).Append(" | ").Append(Percent(c))
					.Append(" | ").Append(Interval(m, c)).Append(" | ").Append(P(c.P)).Append(" | ").Append(P(adjusted[i])).Append(" | ").Append(Word(verdicts[i])).Append(only ? "＊" : "").Append(" |\n");
			}
			if (nearly)
				s.Append("\n＊ 單看這一項像是有差，但一次看 ").Append(main.Length).Append(" 項，總會有一項碰巧過關。校正之後證據不夠。\n");

			LaunchReport.Write(s, launches);

			s.Append("\n## 過關判斷（計畫 02 第 8.4 節）\n\n| 條件 | 門檻 | 這次 | 判定 |\n|---|---|---|---|\n");
			foreach (PassRow row in pass.Rows)
				s.Append("| ").Append(row.Name).Append(" | ").Append(row.Limit).Append(" | ").Append(row.Measured).Append(" | ").Append(Word(row.State)).Append(" |\n");
			s.Append("\n- 主要指標要在錄製前選定一個。錄完才挑好看的那個，會高估效果。\n- A/A 差距＝A 組相鄰兩輪平均差多少。\n- 至少要 ").Append(Limits.PassPairs).Append(" 對。只有和沒裝 ").Append(Limits.ModUnderTest).Append(" 的 C 組比，才算過關。\n- 每分鐘壞幀數、GC 暫停和遊戲速度用全部幀計算。整場都是壞幀時，遊戲越快，每分鐘壞幀數反而越多，請改看壞幀比例。\n");

			Phases(s, a, b);

			s.Append("\n## 兩組差在哪\n\n");
			foreach (string difference in checks.Differences)
				s.Append("- ").Append(difference).Append('\n');
			if (checks.Differences.Count == 0 && checks.Unfair.Count > 0)
				s.Append("- 看上面「條件不同」的警告。").Append(Limits.ModUnderTest).Append(" 和 AI 函式的補丁兩組都一樣。\n");
			else if (checks.Differences.Count == 0)
				s.Append("- 從記錄看不出差別：模組與補丁都一樣。如果這不是 A/A，請確認功能真的有開。\n");

			s.Append("\n## 每輪數值（依時間順序）\n\n");
			RunTable(s, a.Concat(b).OrderBy(r => r.StartedAt).ThenBy(r => r.Folder, StringComparer.Ordinal));

			s.Append("\n## 方法\n\n- 一輪錄製算一個樣本，不是一幀。\n- ");
			s.Append(a.Length == b.Length
				? "兩組輪數相同：依時間順序配對（第 1 個 A 配第 1 個 B，依此類推），用配對 t 檢定。\n"
				: "兩組輪數不同（" + a.Length + " 對 " + b.Length + "）：不能配對，改用不假設變異相同的 Welch t 檢定。時間造成的漂移沒有抵銷。\n");
			s.Append("- 主要指標的結論用 Holm 校正後的 p（<").Append(Limits.Alpha).Append("）。信賴區間沒有校正。過關判斷用沒校正的 p，因為主要指標應該事先選定。\n");
			s.Append("- 同一次啟動裡的多輪會彼此相像。啟動夠多次時，結論要以啟動為單位也成立才算數，主要指標過關也一樣。\n");
			CheckLimits(s);
			return s.ToString();
		}

		public static string Percent(Comparison c) => c.MeanA == 0 ? "—" : (c.Diff / c.MeanA * 100).ToString("+0.0;-0.0;0.0") + "%";

		private static void Headline(StringBuilder s, Recording[] a, Recording[] b, Launches launches, Comparison[] main, Verdict[] byRun)
		{
			int mean = Array.IndexOf(Metric.Main, Metric.Mean);
			string counts = " A 有 " + Count(a, launches?.A) + "、B 有 " + Count(b, launches?.B);
			if (byRun[0] == Verdict.TooFewRuns) {
				s.Append("**不下結論：輪數太少，信心不足。**").Append(counts).Append("，每組至少要 ").Append(Limits.MinRuns).Append(" 輪。\n\n");
				s.Append("- 目前看到的差距（只供參考）：").Append(Change(mean, main)).Append("。\n");
				if (!main[mean].HasInterval)
					s.Append("- 有一組只有 1 輪，沒辦法估計雜訊，所以連信賴區間都算不出來。\n");
				return;
			}
			bool judged = launches != null && launches.CanJudge;
			bool Holds(int i) => !judged || launches.Judge(Metric.Main[i], Metric.Main[i].Compare(launches)) == byRun[i];
			int[] faster = Where(i => byRun[i] == Verdict.Faster && Holds(i)), slower = Where(i => byRun[i] == Verdict.Slower && Holds(i));
			int[] lost = Where(i => byRun[i] != Verdict.Unclear && !Holds(i));

			string unsure = launches != null && !launches.Enough ? "（只看每輪；啟動不到 " + Limits.MinLaunches + " 次，還沒確認）" : "";
			s.Append(faster.Length + slower.Length == 0 ? "**分不出來。**" : "**" + (slower.Length == 0 ? "變快" : faster.Length == 0 ? "變慢" : "有好有壞") + unsure + "。**").Append(counts).Append("。\n\n");
			if (faster.Length + slower.Length == 0)
				s.Append("- 就算有差，忙碌時間平均的差距大約是 ").Append(judged ? Interval(Metric.Mean, Metric.Mean.Compare(launches)) : Interval(Metric.Mean, main[mean])).Append("。\n");
			foreach (int i in faster)
				s.Append("- 變快：").Append(Change(i, main)).Append("。\n");
			foreach (int i in slower)
				s.Append("- 變慢：").Append(Change(i, main)).Append("。\n");
			if (lost.Length > 0)
				s.Append("- 每輪比較像有差，但以啟動為單位不成立，不算數：").Append(string.Join("、", lost.Select(i => Metric.Main[i].Name))).Append("。\n");
			if (launches != null && !launches.Enough)
				s.Append("- **啟動次數不夠**：上面的信賴區間沒有包含重開遊戲的誤差，實際上更寬。\n");

			int[] Where(Func<int, bool> wanted) => Enumerable.Range(0, main.Length).Where(wanted).ToArray();
		}

		private static string Count(Recording[] runs, Recording[][] launches) => runs.Length + " 輪" + (launches == null ? "" : "（" + launches.Length + " 次啟動）");

		private static string DrawOnlyShare(Recording[] runs) => Metric.DrawOnly.Format(Metric.DrawOnly.Values(runs).Average());

		private static string Change(int i, Comparison[] main)
		{
			Metric m = Metric.Main[i];
			return m.Name + " " + m.FormatDiff(main[i].Diff) + "（" + Percent(main[i]) + "）" + (main[i].HasInterval ? "，95% 信賴區間 " + Interval(m, main[i]) : "");
		}

		private static void Warnings(StringBuilder s, Checks checks)
		{
			s.Append("\n## 警告\n\n");
			foreach (string warning in checks.Unfair)
				s.Append("- **條件不同**：").Append(warning).Append("。\n");
			foreach (string warning in checks.Warnings)
				s.Append("- ").Append(warning).Append("。\n");
			if (checks.Unfair.Count + checks.Warnings.Count == 0)
				s.Append("沒有。\n");
		}

		private static void Phases(StringBuilder s, Recording[] a, Recording[] b)
		{
			Metric[] phases = PhaseMetrics(a.Concat(b)).ToArray();
			Comparison[] all = phases.Select(p => p.Compare(a, b)).ToArray();
			double[] adjusted = Comparison.Holm(all.Select(c => c.P).ToArray());
			s.Append("\n## 各階段（探索用，不下結論）\n\n一次比 ").Append(phases.Length).Append(" 個階段，一定有幾個碰巧差很多。只用來找下一步要查什麼。列出差值最大的前 ").Append(Limits.TopPhases).Append(" 項，是有跑更新的幀的平均。\n\n");
			s.Append("| 階段 | A 平均 | B 平均 | 差值 | 百分比 | 校正後 p |\n|---|---:|---:|---:|---:|---:|\n");
			foreach (int i in Enumerable.Range(0, all.Length).OrderByDescending(i => Math.Abs(all[i].Diff)).Take(Limits.TopPhases))
				s.Append("| ").Append(phases[i].Name).Append(" | ").Append(phases[i].Format(all[i].MeanA)).Append(" | ").Append(phases[i].Format(all[i].MeanB)).Append(" | ")
					.Append(phases[i].FormatDiff(all[i].Diff)).Append(" | ").Append(Percent(all[i])).Append(" | ").Append(P(adjusted[i])).Append(" |\n");
		}

		/// <summary>Phases every recording has. Waiting is left out: it shrinks whenever the work grows.</summary>
		private static IEnumerable<Metric> PhaseMetrics(IEnumerable<Recording> runs) =>
			runs.First().Phases.Where(p => !p.IsIdle && runs.All(r => IndexOf(r, p.Id) >= 0))
				.Select(p => new Metric(p.Label, Unit.Ms, r => r.Updating.Phases[IndexOf(r, p.Id)].AllMs));

		private static int IndexOf(Recording run, string phase) => Array.FindIndex(run.Phases, p => p.Id == phase);

		private static void RunTable(StringBuilder s, IEnumerable<Recording> runs)
		{
			s.Append("| 輪 | 資料夾 | 秒 | 有更新的幀 | 只有繪製 |").Append(string.Concat(Metric.Main.Select(m => " " + m.Name + " |"))).Append("\n|---|---|---:|---:|---:|").Append(string.Concat(Metric.Main.Select(_ => "---:|"))).Append('\n');
			foreach (Recording r in runs)
				s.Append("| ").Append(r.Id).Append(" | ").Append(r.Folder).Append(" | ").Append(F1(r.Report.Seconds)).Append(" | ").Append(r.Updating.Frames).Append(" | ").Append(Metric.DrawOnly.Format(Metric.DrawOnly.Get(r))).Append(" |")
					.Append(string.Concat(Metric.Main.Select(m => " " + m.Format(m.Get(r)) + " |"))).Append('\n');
		}

		private static void SummaryRow(StringBuilder s, string name, Func<Metric, string> cell) =>
			s.Append("| **").Append(name).Append("** | | | | |").Append(string.Concat(Metric.Main.Select(m => " " + cell(m) + " |"))).Append('\n');

		private static void CheckLimits(StringBuilder s) =>
			s.Append("- 警告的界線：錄製短於 ").Append(Limits.ShortSeconds).Append(" 秒；離群＝和同組中位數差超過 ").Append(Limits.OutlierPercent).Append("% 且超過 ").Append(Limits.OutlierMads)
				.Append(" 倍的穩健標準差，p99 和最差 1% 改用 ").Append(Limits.OutlierTailPercent).Append("%（每組至少 4 輪才檢查）；場景內容相差超過 ").Append(Limits.ContentPercent).Append("%。\n");

		private static double Detectable(Metric metric, Recording[] runs, int pairs) => Comparison.Detectable(Comparison.Sd(metric.Values(runs)), pairs);

		private static string DetectableText(Metric metric, Recording[] runs, int pairs)
		{
			double smallest = Detectable(metric, runs, pairs);
			// Percentages of a percentage confuse more than they help.
			return metric.FormatDiff(smallest).TrimStart('+') + (metric.Unit == Unit.Share ? "" : "（" + Share(smallest, metric.Values(runs).Average()) + "）");
		}

		private static bool TooNoisy(Metric metric, Recording[] runs, int pairs)
		{
			double smallest = Detectable(metric, runs, pairs);
			return smallest > Limits.ImproveMs && smallest > Limits.ImprovePercent / 100 * metric.Values(runs).Average();
		}

		public static string Interval(Metric m, Comparison c) => c.HasInterval ? m.FormatRange(c.Low, c.High) : "—";

		public static string Share(double part, double whole) => whole == 0 ? "—" : (part / whole * 100).ToString("0.0") + "%";

		public static string P(double p) => double.IsNaN(p) ? "—" : p < 0.001 ? "<0.001" : p.ToString("0.000");

		private static string F1(double value) => value.ToString("0.0");

		public static string Word(Verdict verdict) => verdict switch {
			Verdict.Faster => "變快",
			Verdict.Slower => "變慢",
			Verdict.Unclear => "分不出來",
			_ => "不下結論",
		};

		private static string Word(State state) => state switch {
			State.Pass => "符合",
			State.Fail => "不符合",
			State.Unknown => "不能判定",
			_ => "要另外確認",
		};
	}
}
