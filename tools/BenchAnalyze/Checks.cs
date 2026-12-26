using System;
using System.Collections.Generic;
using System.Linq;
using ZenithFocus.Shared;

namespace BenchAnalyze
{
	/// <summary>Reasons not to trust the numbers. Nothing here removes a recording.</summary>
	internal sealed class Checks
	{
		private static readonly Dictionary<string, string> SettingNames = new() {
			["scene"] = "場景",
			["bench_version"] = "量測模組版本",
			["cpu"] = "處理器",
			["gpu"] = "顯示卡",
			["back_buffer_width"] = "解析度（寬）",
			["back_buffer_height"] = "解析度（高）",
			["window_mode"] = "視窗模式",
			["refresh_rate_hz"] = "螢幕更新率",
			["frame_skip"] = "Frame Skip",
			["vsync"] = "垂直同步",
			["quality_auto"] = "自動畫質",
			["quality_setting"] = "畫質",
			["quality_now"] = "目前畫質值",
			["lighting_mode"] = "光照模式",
			["zoom"] = "鏡頭縮放",
			["ui_scale"] = "介面縮放",
		};

		private static readonly (string Name, Func<Recording, double> Get)[] Content = {
			("敵怪與 NPC 數量", r => r.Report.MaxNpcs),
			("彈幕數量", r => r.Report.MaxProjectiles),
			("粒子數量", r => r.Report.MaxDusts),
			("預估 AI 呼叫數", r => r.Report.MeanAiCalls),
		};

		private readonly Recording[] _a;
		private readonly Recording[] _b;
		private readonly Recording[] _all;

		/// <summary>The recordings were not made under the same conditions, so a difference proves nothing.</summary>
		public List<string> Unfair { get; } = new();
		public List<string> Warnings { get; } = new();
		/// <summary>What sets the two sides apart on purpose.</summary>
		public List<string> Differences { get; } = new();

		/// <summary><paramref name="b"/> is empty when a single group is checked.</summary>
		public Checks(Recording[] a, Recording[] b)
		{
			_a = a;
			_b = b;
			_all = a.Concat(b).ToArray();
			Conditions();
			if (b.Length > 0) {
				ContentAmount();
				RecordingOrder();
			}
			StartedOnce();
			Runs();
			Outliers(a);
			Outliers(b);
		}

		private void Conditions()
		{
			foreach (string key in _all.SelectMany(r => r.Settings.Keys).Distinct())
				Compare(SettingNames.GetValueOrDefault(key, key), r => r.Settings.GetValueOrDefault(key, "沒有記錄"), mayDiffer: false);
			OnlyOneSideHas("A 組", _a, _b);
			OnlyOneSideHas("B 組", _b, _a);
			foreach (string mod in _all.SelectMany(r => r.Mods.Keys).Distinct().Where(m => m == Limits.ModUnderTest || !(OnlyIn(m, _a, _b) || OnlyIn(m, _b, _a))))
				Compare("模組「" + mod + "」", r => r.Mods.GetValueOrDefault(mod, "沒裝"), mayDiffer: mod == Limits.ModUnderTest);
			foreach (string function in _all.SelectMany(r => r.Patches.Keys).Distinct())
				Compare("改到「" + function + "」的模組", r => r.Patches.GetValueOrDefault(function, "沒有記錄"), mayDiffer: true);
		}

		private static bool OnlyIn(string mod, Recording[] side, Recording[] other) =>
			side.Select(r => r.Mods.GetValueOrDefault(mod)).Distinct().Count() == 1 && !other.Any(r => r.Mods.ContainsKey(mod));

		/// <summary>One line for all of them: a mod pack can hold a hundred.</summary>
		private void OnlyOneSideHas(string name, Recording[] side, Recording[] other)
		{
			if (side.Length == 0 || other.Length == 0)
				return;
			string[] extra = side[0].Mods.Where(m => m.Key != Limits.ModUnderTest && OnlyIn(m.Key, side, other)).Select(m => m.Key + " " + m.Value).ToArray();
			if (extra.Length > 0)
				Unfair.Add(name + "多裝了 " + extra.Length + " 個模組：" + string.Join("、", extra));
		}

		/// <param name="mayDiffer">Expected between the sides, but never inside one.</param>
		private void Compare(string name, Func<Recording, string> get, bool mayDiffer)
		{
			var groups = _all.GroupBy(get).ToArray();
			bool betweenSides = _b.Length > 0 && groups.Length == 2 && groups.Any(g => g.ToHashSet().SetEquals(_a));
			if (groups.Length > 1)
				(mayDiffer && betweenSides ? Differences : Unfair).Add(name + "不同：" + string.Join("；", groups.Select(g => Who(g) + "是「" + g.Key + "」")));
		}

		private void ContentAmount()
		{
			var found = new List<string>();
			foreach ((string name, var get) in Content) {
				double a = _a.Average(get), b = _b.Average(get);
				if (Math.Abs(b - a) > Limits.ContentPercent / 100 * Math.Max(a, b))
					found.Add(name + " " + a.ToString("0") + " 對 " + b.ToString("0"));
			}
			if (found.Count > 0)
				Unfair.Add("場景內容不一樣多（A 對 B）：" + string.Join("、", found));
		}

		private void RecordingOrder()
		{
			var order = _all.OrderBy(r => r.StartedAt).ThenBy(r => r.Folder, StringComparer.Ordinal).Select(r => Array.IndexOf(_b, r) >= 0).ToArray();
			int switches = order.Zip(order.Skip(1), (x, y) => x != y).Count(x => x);
			if (switches == 1)
				Unfair.Add("兩組完全沒有交錯錄製（一組全部錄完才錄另一組）。電腦變熱、背景程式造成的漂移，會和真正的差異混在一起。請改用 ABBA 順序");
			else if (_a.Length == _b.Length && !Alternates(order) && !LaunchesAlternate())
				Warnings.Add("錄製順序不是一組一組相鄰的 A、B，配對只能抵銷一部分漂移。建議用 ABBA 順序");
		}

		/// <summary>Neighbours in time, two by two, are one of each side.</summary>
		private static bool Alternates(bool[] order) => order.Chunk(2).All(pair => pair.Length == 2 && pair[0] != pair[1]);

		private bool LaunchesAlternate()
		{
			var launches = Launches.Of(_a, _b);
			return launches != null && Alternates(launches.A.Select(l => (l[0].StartedAt, IsB: false)).Concat(launches.B.Select(l => (l[0].StartedAt, IsB: true)))
				.OrderBy(l => l.StartedAt).Select(l => l.IsB).ToArray());
		}

		private void StartedOnce()
		{
			Each(r => r.Launch == null, "舊版錄製，沒有記錄是哪一次啟動遊戲。看不出重開遊戲的誤差，請自己確認至少重開 " + Limits.MinLaunches + " 次");
			foreach (Recording[] side in new[] { _a, _b })
				if (side.Length > 0 && side.All(r => r.Launch != null) && side.Select(r => r.Launch).Distinct().Count() == 1)
					Warnings.Add(Who(side) + "都來自同一次啟動：**重開遊戲的誤差沒有算進去**，真正的不確定比信賴區間寬");
		}

		private void Runs()
		{
			Each(r => r.Truncated, "錄到上限自動停止，後面沒有錄到");
			Each(r => r.QualityAuto, "畫質是「自動」，遊戲會自己改變畫質");
			Each(r => r.Report.UnfocusedFrames > 0, "有視窗失焦的幀，節奏可能不同", r => r.Report.UnfocusedFrames);
			Each(r => r.Report.PausedFrames + r.Report.MenuFrames > 0, "有暫停或選單的幀，已排除在分析之外", r => r.Report.PausedFrames + r.Report.MenuFrames);
			Each(r => r.Report.JitMethods >= SummaryText.ManyJitMethods || r.Report.JitMainMs > SummaryText.ManyJitMainShare * r.Report.BusyMean * r.Report.Frames,
				"錄製中有大量新編譯，會讓遊戲暫時變慢");
			Each(r => r.Report.Seconds < Limits.ShortSeconds,
				"錄製不到 " + Limits.ShortSeconds + " 秒（最短 " + _all.Min(r => r.Report.Seconds).ToString("0.0") + " 秒），p99 和最差 1% 只由少數幾幀決定");
			foreach (string note in _all.SelectMany(r => r.Notes).Distinct())
				Each(r => r.Notes.Contains(note), "錄製備註「" + note.TrimEnd('。') + "」");
		}

		private void Each(Func<Recording, bool> test, string message, Func<Recording, int> count = null)
		{
			var hit = _all.Where(test).ToArray();
			if (hit.Length > 0)
				Warnings.Add(Who(hit) + "：" + message + (count == null ? "" : "，共 " + hit.Sum(count) + " 幀"));
		}

		private void Outliers(Recording[] group)
		{
			// With three recordings the middle one says nothing about which of the others is off.
			if (group.Length < 4)
				return;
			foreach (Recording run in group) {
				var found = new List<string>();
				foreach (Metric metric in Metric.Main) {
					// A share that is often zero has no useful relative distance.
					if (metric == Metric.BadShare)
						continue;
					double least = metric == Metric.P99 || metric == Metric.Worst1 ? Limits.OutlierTailPercent : Limits.OutlierPercent;
					double[] values = metric.Values(group);
					double middle = Median(values);
					double spread = 1.4826 * Median(values.Select(v => Math.Abs(v - middle)).ToArray());
					double off = metric.Get(run) - middle;
					if (Math.Abs(off) > Limits.OutlierMads * spread && Math.Abs(off) > least / 100 * middle)
						found.Add(metric.Name + " " + (off / middle * 100).ToString("+0.0;-0.0") + "%");
				}
				if (found.Count > 0)
					Warnings.Add(run.Id + "：明顯離群，和同組中位數相比 " + string.Join("、", found) + "。**沒有剔除**，請查當時有沒有其他程式在跑");
			}
		}

		private static double Median(double[] values)
		{
			double[] sorted = values.Order().ToArray();
			return Stats.Median(sorted, sorted.Length);
		}

		private string Who(IEnumerable<Recording> some)
		{
			var set = some.ToHashSet();
			if (set.Count == _all.Length)
				return "全部 " + _all.Length + " 輪";
			if (_b.Length > 0 && set.SetEquals(_a))
				return "A 組";
			if (_b.Length > 0 && set.SetEquals(_b))
				return "B 組";
			return string.Join("、", _all.Where(set.Contains).Select(r => r.Id));
		}
	}
}
