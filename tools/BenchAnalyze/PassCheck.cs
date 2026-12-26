using System;
using System.Collections.Generic;
using System.Linq;

namespace BenchAnalyze
{
	internal enum State { Pass, Fail, Unknown, Elsewhere }

	internal sealed record PassRow(string Name, string Limit, string Measured, State State);

	/// <summary>The "clearly smoother" rule of plan 02, section 8.4.</summary>
	internal sealed class PassCheck
	{
		public List<PassRow> Rows { get; } = new();
		public string Conclusion { get; private init; }

		/// <param name="launches">Null when the recordings do not tell.</param>
		public static PassCheck Of(Recording[] a, Recording[] b, Checks checks, Launches launches)
		{
			PassRow[] primary = { Improves(Metric.P99, a, b, launches), Improves(Metric.Worst1, a, b, launches) };
			var others = new List<PassRow> {
				NotWorse(Metric.Speed, a, b),
				NotWorse(Metric.BadShare, a, b),
				WithinPercent(Metric.Median, Limits.MedianWorsePercent, a, b),
				WithinPercent(Metric.GcPause, Limits.ResourceWorsePercent, a, b),
				WithinPercent(Metric.Allocated, Limits.ResourceWorsePercent, a, b),
				WithinPercent(Metric.Memory, Limits.ResourceWorsePercent, a, b),
			};
			others.Add(new PassRow("啟動次數", "每組至少 " + Limits.MinLaunches + " 次", launches == null ? "舊版錄製沒有記錄" : "A " + launches.A.Length + " 次、B " + launches.B.Length + " 次",
				launches == null ? State.Elsewhere : launches.Enough ? State.Pass : State.Unknown));
			string idleLimit = "變差不超過 " + Limits.IdleWorseMs + " ms";
			others.Add(a.Concat(b).All(r => r.Scene == "s0")
				? Within(Metric.Mean, "待機場景 S0（忙碌時間平均）", idleLimit, Limits.IdleWorseMs, a, b)
				: new PassRow("待機場景 S0", idleLimit, "這份資料不是 S0", State.Elsewhere));
			others.Add(new PassRow("正確性測試", "全過", "工具看不到", State.Elsewhere));

			int runs = Math.Min(a.Length, b.Length);
			string passed = string.Join("、", primary.Where(r => r.State == State.Pass).Select(r => r.Name));
			string failed = string.Join("、", others.Where(r => r.State == State.Fail).Select(r => r.Name));
			string unknown = string.Join("、", others.Where(r => r.State == State.Unknown).Select(r => r.Name));
			string conclusion;
			if (runs < Limits.MinRuns)
				conclusion = "不能判定：輪數太少。計畫要求至少 " + Limits.PassPairs + " 對。";
			else if (checks.Unfair.Count > 0)
				conclusion = "不能判定：兩組的條件不同，見警告。";
			else if (failed.Length > 0)
				conclusion = "沒過關：" + failed + " 變差太多。";
			else if (passed.Length == 0)
				conclusion = "沒過關：主要指標沒有達到門檻。";
			else if (a.Any(r => r.Mods.ContainsKey(Limits.ModUnderTest)))
				conclusion = passed + " 達到門檻，但 A 組也裝了 " + Limits.ModUnderTest + "。要和完全沒裝的 C 組比，才能算過關。";
			else if (runs < Limits.PassPairs)
				conclusion = "還不能判定：" + passed + " 達到門檻，但只有 " + runs + " 輪，計畫要求至少 " + Limits.PassPairs + " 對。";
			else if (unknown.Length > 0)
				conclusion = "還不能判定：" + passed + " 達到門檻，但資料不夠，不能確定：" + unknown + "。";
			else
				conclusion = passed + " 達到門檻，其他看得到的條件也都符合。還要另外確認：" + string.Join("、", others.Where(r => r.State == State.Elsewhere).Select(r => r.Name)) + "。";

			var result = new PassCheck { Conclusion = conclusion };
			result.Rows.AddRange(primary);
			result.Rows.AddRange(others);
			return result;
		}

		private static PassRow Improves(Metric metric, Recording[] a, Recording[] b, Launches launches)
		{
			Comparison c = metric.Compare(a, b);
			double gain = -c.Diff, noise = Comparison.TypicalStep(metric.Values(a));
			bool pass = gain >= Limits.ImprovePercent / 100 * c.MeanA && gain >= Limits.ImproveMs && c.P < Limits.Alpha && gain > Limits.NoiseFactor * noise;
			string byLaunch = "";
			if (launches != null && launches.CanJudge) {
				Comparison l = metric.Compare(launches);
				pass &= launches.Judge(metric, l) == Verdict.Faster;
				byLaunch = "，以啟動為單位 p " + Report.P(l.P);
			}
			return new PassRow(metric.Name,
				"主要指標：改善 ≥" + Limits.ImprovePercent + "% 且 ≥" + Limits.ImproveMs + " ms，p<" + Limits.Alpha + "，大於 A/A 差距的 " + Limits.NoiseFactor + " 倍",
				Change(metric, c) + (c.HasInterval ? "，p " + Report.P(c.P) : "") + (double.IsNaN(noise) ? "" : "，A/A 差距 " + metric.Format(noise)) + byLaunch,
				Enough(c, pass ? State.Pass : State.Fail));
		}

		/// <summary>The plan gives no margin here, so this can only say that no loss was found, not that there is none.</summary>
		private static PassRow NotWorse(Metric metric, Recording[] a, Recording[] b)
		{
			Comparison c = metric.Compare(a, b);
			bool worse = c.Judge(c.P, metric.HigherIsBetter) == Verdict.Slower;
			return new PassRow(metric.Name, "不變差（沒有測出變差）", Change(metric, c), Enough(c, worse ? State.Fail : State.Pass));
		}

		private static PassRow WithinPercent(Metric metric, double percent, Recording[] a, Recording[] b) =>
			Within(metric, metric.Name, "變差不超過 " + percent + "%", percent / 100 * metric.Values(a).Average(), a, b);

		/// <summary>Passes only when the whole interval stays inside the limit.</summary>
		private static PassRow Within(Metric metric, string name, string limit, double allowed, Recording[] a, Recording[] b)
		{
			Comparison c = metric.Compare(a, b);
			State state = c.High <= allowed ? State.Pass : c.Diff > allowed ? State.Fail : State.Unknown;
			return new PassRow(name, limit, Change(metric, c) + (c.HasInterval ? "，最壞可能 " + metric.FormatDiff(c.High) : ""), Enough(c, state));
		}

		private static State Enough(Comparison c, State state) => c.Fewest < Limits.MinRuns ? State.Unknown : state;

		private static string Change(Metric metric, Comparison c) => metric.FormatDiff(c.Diff) + "（" + Report.Percent(c) + "）";
	}
}
