using System;
using System.Linq;
using System.Text;

namespace BenchAnalyze
{
	/// <summary>The part of the report that treats one game launch as one sample.</summary>
	internal static class LaunchReport
	{
		public static void Write(StringBuilder s, Launches launches)
		{
			s.Append("\n## 以啟動為單位\n\n");
			if (launches == null) {
				s.Append("有舊版錄製，沒有記錄是哪一次啟動，不能這樣比較。\n");
				return;
			}
			List(s, "A 組", launches.A);
			List(s, "B 組", launches.B);
			if (!launches.CanCompare) {
				s.Append("\n有一組只有 1 次啟動，不能這樣比較。\n");
				return;
			}
			s.Append("\n每次啟動先平均，再比較。這裡的 p 沒有校正，用來檢驗上面的結論。");
			s.Append(launches.CanJudge ? "\n" : "**啟動少於 " + Limits.MinLaunches + " 次（或錄製少於 " + Limits.MinRuns + " 輪），只列數字，不下結論。**\n");
			s.Append("\n| 指標 | A 平均 | B 平均 | 差值 | 百分比 | 95% 信賴區間 | p | 結論 |\n|---|---:|---:|---:|---:|---:|---:|---|\n");
			foreach (Metric m in Metric.Main) {
				Comparison c = m.Compare(launches);
				s.Append("| ").Append(m.Name).Append(" | ").Append(m.Format(c.MeanA)).Append(" | ").Append(m.Format(c.MeanB)).Append(" | ").Append(m.FormatDiff(c.Diff)).Append(" | ").Append(Report.Percent(c))
					.Append(" | ").Append(Report.Interval(m, c)).Append(" | ").Append(Report.P(c.P)).Append(" | ").Append(Report.Word(launches.Judge(m, c))).Append(" |\n");
			}
			s.Append("\n重開遊戲造成的差異（各次啟動的平均，最大減最小），和同一次啟動裡每輪的標準差：\n\n");
			s.Append("| 指標 | A 重開 | A 同次啟動 | B 重開 | B 同次啟動 |\n|---|---:|---:|---:|---:|\n");
			foreach (Metric m in Metric.Main)
				s.Append("| ").Append(m.Name).Append(Spread(m, launches.A)).Append(Spread(m, launches.B)).Append(" |\n");
		}

		/// <summary>For repeated recordings of one group.</summary>
		public static void WriteSpread(StringBuilder s, Recording[] runs)
		{
			Launches launches = Launches.Of(runs, Array.Empty<Recording>());
			if (launches == null || launches.A.Length < 2)
				return;
			s.Append("\n## 重開遊戲的差異\n\n");
			List(s, "這些錄製", launches.A);
			s.Append("\n| 指標 | 各次啟動的平均，最大減最小 | 同一次啟動裡每輪的標準差 |\n|---|---:|---:|\n");
			foreach (Metric m in Metric.Main)
				s.Append("| ").Append(m.Name).Append(Spread(m, launches.A)).Append(" |\n");
		}

		private static void List(StringBuilder s, string side, Recording[][] launches)
		{
			s.Append("- ").Append(side).Append("來自 **").Append(launches.Length).Append(" 次啟動**：")
				.Append(string.Join("；", launches.Select((l, i) => "第 " + (i + 1) + " 次 " + string.Join("、", l.Select(r => r.Id)) + "（該次的第 " + string.Join("、", l.Select(r => r.NumberInLaunch)) + " 段錄製）"))).Append("。\n");
		}

		private static string Spread(Metric m, Recording[][] launches)
		{
			double[] means = m.Values(launches);
			double range = means.Max() - means.Min();
			// Pooled over the launches, so a difference between them does not count here.
			double squares = launches.Sum(l => l.Length < 2 ? 0 : Math.Pow(Comparison.Sd(m.Values(l)), 2) * (l.Length - 1));
			int freedom = launches.Sum(l => l.Length - 1);
			return " | " + m.Format(range) + (m.Unit == Unit.Share ? "" : "（" + Report.Share(range, means.Average()) + "）") + " | " + (freedom == 0 ? "—" : m.Format(Math.Sqrt(squares / freedom)));
		}
	}
}
