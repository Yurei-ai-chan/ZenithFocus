using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using BenchAnalyze;
using ZenithFocus.Shared;
using ZenithFocusBench;
using static AnalyzeTests.Check;

namespace AnalyzeTests
{
	/// <summary>The whole command on files in a temporary folder.</summary>
	internal static class CommandTests
	{
		private const string Abba = "ABBABAAB";

		private static string s_root;

		public static void Run()
		{
			Check.Run("command: files give the same numbers as the game mod", RoundTrip);
			Check.Run("command: clear improvement", Improvement);
			Check.Run("command: too few recordings", TooFew);
			Check.Run("command: different counts", DifferentCounts);
			Check.Run("command: detailed sampling is refused", Detailed);
			Check.Run("command: different settings", Settings);
			Check.Run("command: tested mod installed in only part of a group", MixedGroup);
			Check.Run("command: warnings about single recordings", Warnings);
			Check.Run("command: recorded in two blocks", Blocks);
			Check.Run("command: repeated recordings", Repeat);
			Check.Run("command: frames that only draw", DrawOnlyFrames);
			Check.Run("command: launches", ByLaunch);
			Check.Run("command: recordings without a launch", WithoutLaunch);
			Check.Run("command: types", Types);
			Check.Run("command: no private data, any culture, file output", Output);
			Check.Run("command: bad input", BadInput);
		}

		private static void RoundTrip() => InFolder(() => {
			FrameBuffer frames = new Synthetic(1).Frames(1, (i, row) => {
				row[FrameCol.JitMethods] = i % 7;
				row[FrameCol.JitMainSpan] = i % 7 * 1234;
				row[FrameCol.Flags] = i < 5 ? FrameFlag.Paused : i < 8 ? FrameFlag.Menu : i < 20 ? FrameFlag.Unfocused : 0;
			});
			Synthetic.Write(s_root, Synthetic.Session("one", 0, false), frames);
			FrameReport expected = FrameAnalyzer.Analyze(frames, null, BenchPhases.All, Synthetic.Frequency);
			Recording run = Recording.Load(Directory.GetDirectories(s_root)[0]);
			FrameReport r = run.Report;
			Equal(292, r.Frames, "frames");
			Equal(expected.BusyMean, r.BusyMean, "mean");
			Equal(expected.BusyMedian, r.BusyMedian, "median");
			Equal(expected.BusyP99, r.BusyP99, "p99");
			Equal(expected.BusyWorst1, r.BusyWorst1, "worst 1 %");
			Equal(expected.BadFrames, r.BadFrames, "bad frames");
			Equal(expected.GameSpeed, r.GameSpeed, "game speed");
			Equal(expected.GcPauseMs, r.GcPauseMs, "gc pause");
			Equal(expected.AllocAll, r.AllocAll, "allocation");
			Equal(expected.JitMethods, r.JitMethods, "compiled methods");
			Near(expected.JitMainMs, r.JitMainMs, "compile time", 1e-9);
			Equal(5 + 3, r.PausedFrames + r.MenuFrames, "paused and menu");
			Equal(12, r.UnfocusedFrames, "unfocused");
			foreach (Metric m in Metric.Main)
				Equal(m.Get(run), m.Get(new Recording { Report = r, Updating = r }), m.Name + " is unchanged when every frame ran an update");
			for (int p = 0; p < BenchPhases.Count; p++)
				Equal(expected.Phases[p].AllMs, r.Phases[p].AllMs, BenchPhases.All[p].Id);
			Near(1e9, run.WorkingSetPeak, "working set");
		});

		private static void Improvement() => InFolder(() => {
			WriteRuns(Abba + Abba, 0.85);
			string text = Compare();
			Contains(text, "**變快。** A 有 8 輪（4 次啟動）、B 有 8 輪（4 次啟動）。", "headline");
			Contains(text, "- 變快：忙碌時間平均 -", "says how much");
			Contains(text, "過關判斷：忙碌時間 p99、最差 1% 平均 達到門檻，其他看得到的條件也都符合。還要另外確認：待機場景 S0、正確性測試。", "pass rule");
			Contains(text, "| 忙碌時間中位數 | 變差不超過 3% |", "limits are listed");
			Contains(text, "- 模組「ZenithFocus」不同：A 組是「沒裝」；B 組是「0.1.0」", "the tested mod is listed");
			Contains(text, "依時間順序配對", "method");
			Contains(text, "## 各階段（探索用，不下結論）", "phases are exploratory");
			Contains(text, "| 更新：彈幕 | ", "phase table");
			Lacks(text, "條件不同", "nothing unfair");
			Lacks(text, "NaN", "no NaN");
			Lacks(text, "舊版錄製", "every launch is known");
		});

		private static void TooFew() => InFolder(() => {
			WriteRuns(Abba, 0.7);
			string text = Compare();
			Contains(text, "**不下結論：輪數太少，信心不足。** A 有 4 輪（2 次啟動）、B 有 4 輪（2 次啟動），每組至少要 5 輪。", "headline");
			Contains(text, "不能判定：輪數太少", "pass rule");
			Lacks(text, "變快", "no verdict anywhere");
			string single = Compare("*-A0", "*-B1");
			Contains(single, "只有 1 輪，沒辦法估計雜訊", "one each");
			Lacks(single, "NaN", "no NaN");
		});

		private static void DifferentCounts() => InFolder(() => {
			WriteRuns("ABBABAABABBAA", 0.85);
			string text = Compare();
			Contains(text, "**變快。** A 有 7 輪（4 次啟動）、B 有 6 輪（3 次啟動）。", "headline");
			Contains(text, "兩組輪數不同（7 對 6）：不能配對，改用不假設變異相同的 Welch t 檢定", "says so");
			Contains(text, "還不能判定", "fewer than eight pairs do not pass");
		});

		private static void Detailed() => InFolder(() => {
			WriteRuns(Abba + "A", 1, (info, i) => info.Detailed = i == 8);
			foreach (string[] args in new[] { new[] { "ab", In("*-A*"), In("*-B*") }, new[] { "aa", In("*-A*") } }) {
				(int code, string text, string error) = Command(args);
				Equal(Cli.Refused, code, args[0] + " exit code");
				Equal("", text, args[0] + " prints no result");
				Contains(error, "拒絕比較", args[0] + " says why");
				Contains(error, "-A8", args[0] + " names the recording");
			}
		});

		private static void Settings() => InFolder(() => {
			WriteRuns(Abba + Abba, 0.85, (info, i) => {
				if (IsB(info)) {
					info.BackBufferWidth = 1280;
					info.RefreshRate = 144;
					info.FrameSkip = "開";
					info.QualitySetting = "低";
					info.Mods.Add(new ModEntry("OtherMod", "2.0"));
				}
			});
			string text = Compare();
			Contains(text, "**條件不同**：解析度（寬）不同：A 組是「1920」；B 組是「1280」", "resolution");
			Contains(text, "**條件不同**：螢幕更新率不同", "refresh rate");
			Contains(text, "**條件不同**：Frame Skip不同", "frame skip");
			Contains(text, "**條件不同**：畫質不同", "quality");
			Contains(text, "**條件不同**：B 組多裝了 1 個模組：OtherMod 2.0", "other mod");
			Lacks(text, "**條件不同**：模組「ZenithFocus」", "the tested mod is no warning");
			Contains(text, "先看警告", "mentioned in the conclusion");
			Contains(text, "過關判斷：不能判定：兩組的條件不同", "cannot pass");
		});

		private static void MixedGroup() => InFolder(() => {
			WriteRuns(Abba + Abba, 0.85);
			string repeat = Command("aa", In("*")).Text;
			Contains(repeat, "**條件不同**：模組「ZenithFocus」不同", "repeated recordings must all be the same");
			Contains(repeat, "先看警告", "mentioned in the conclusion");
			string text = Compare();
			Lacks(text, "條件不同", "a clean split is expected");
			Directory.Delete(s_root, recursive: true);
			WriteRuns(Abba + Abba, 0.85, (info, i) => {
				if (i == 1)
					info.Mods.RemoveAll(m => m.Name == "ZenithFocus");
			});
			text = Compare();
			Contains(text, "**條件不同**：模組「ZenithFocus」不同", "one side is mixed");
			Contains(text, "過關判斷：不能判定", "cannot pass");
		});

		private static void Warnings() => InFolder(() => {
			WriteRuns(Abba + Abba, 1, (info, i) => {
				info.Truncated = i == 0;
				info.QualityAuto = true;
				if (i == 3)
					info.Notes.Add("錄製期間執行了 1 個外部控制指令。");
			}, (i, frame, row) => {
				if (i == 0 && frame < 10)
					row[FrameCol.Flags] = FrameFlag.Unfocused;
				if (i == 1 && frame < 4)
					row[FrameCol.Flags] = FrameFlag.Paused;
				if (i == 2)
					row[FrameCol.JitMethods] = 10;
			}, i => i == 4 ? 1.3 : 1);
			string text = Compare();
			Contains(text, "- A1：錄到上限自動停止", "truncated");
			Contains(text, "- 全部 16 輪：畫質是「自動」", "automatic quality");
			Contains(text, "- A1：有視窗失焦的幀，節奏可能不同，共 10 幀", "unfocused");
			Contains(text, "- B1：有暫停或選單的幀，已排除在分析之外，共 4 幀", "paused");
			Contains(text, "- B2：錄製中有大量新編譯", "compiling");
			Contains(text, "- A2：錄製備註「錄製期間執行了 1 個外部控制指令」", "external command");
			Contains(text, "- 全部 16 輪：錄製不到 30 秒", "short");
			Contains(text, "- B3：明顯離群", "outlier");
			Equal(16, text.Split('\n').Count(line => line.Contains("-s1-")), "the outlier is still in the table");
			Contains(text, "| B3 |", "and keeps its row");
		});

		private static void Blocks() => InFolder(() => {
			WriteRuns("AAAAAAAABBBBBBBB", 0.85);
			string text = Compare();
			Contains(text, "兩組完全沒有交錯錄製", "warned");
			Contains(text, "過關判斷：不能判定", "cannot pass");
		});

		private static void Repeat() => InFolder(() => {
			WriteRuns("AAAAAAAA", 1);
			(int code, string text, _) = Command("aa", In("*-A*"));
			Equal(Cli.Ok, code, "exit code");
			Contains(text, "**用 8 對來比較時，大約能分辨這麼小的差異：**", "headline");
			Contains(text, "| **標準差（占平均）** |", "spread");
			Contains(text, "| R8 |", "every recording");
			Contains(Command("aa", In("*-A0;*-A1;*-A2")).Text, "**信心不足：只有 3 輪", "too few");
			Contains(Command("aa", In("*-A0")).Text, "**只有 1 輪", "one");
		});

		private static void DrawOnlyFrames() => InFolder(() => {
			// Both sides differ by 10 % in every frame that updates, but the slower one has less time left for extra frames.
			var s = new Synthetic(21) { FastScreen = true, RunNoise = 0 };
			for (int i = 0; i < 12; i++) {
				bool isB = Abba[i % 8] == 'B';
				SessionInfo info = Synthetic.Session((isB ? "B" : "A") + i, i, isB);
				info.LaunchId = "L" + i / 4;
				Synthetic.Write(s_root, info, s.Frames(isB ? 1.1 : 1));
			}
			Recording a = Recording.Load(Directory.GetDirectories(s_root, "*-A0")[0]), b = Recording.Load(Directory.GetDirectories(s_root, "*-B1")[0]);
			Equal(300, a.Updating.Frames, "only the frames with an update");
			Equal(a.Report.Frames - a.Report.FramesWithoutUpdate, a.Updating.Frames, "the rest only drew");
			True(a.Report.FramesWithoutUpdate > 100, "there are many of them");
			Near(1.1, b.Updating.BusyMean / a.Updating.BusyMean, "true ratio", 0.01);
			True(b.Report.BusyMean / a.Report.BusyMean > 1.15, "all frames together exaggerate it");
			string text = Compare();
			Contains(text, "只算有跑遊戲更新的幀", "says which frames");
			Contains(text, "這種幀的比例：A 組平均 " + Metric.DrawOnly.Format(Metric.DrawOnly.Get(a)), "share of the others");
			Contains(text, "| 配置量（每次更新） | 變差不超過 5% | 0.0 KB（0.0%）", "allocation is not mixed up either");
		});

		private static void ByLaunch() => InFolder(() => {
			WriteRuns("AAABBBBBBAAA", 0.8, (info, i) => info.LaunchId = "L" + i / 3);
			string text = Compare();
			Contains(text, "- A 組來自 **2 次啟動**：第 1 次 A1、A2、A3（該次的第 1、2、3 段錄製）；第 2 次 A4、A5、A6", "launches are listed");
			Contains(text, "**啟動少於 3 次（或錄製少於 5 輪），只列數字，不下結論。**", "two are not enough");
			Contains(text, "**變快（只看每輪；啟動不到 3 次，還沒確認）。** A 有 6 輪（2 次啟動）", "headline says it is not confirmed");
			Contains(text, "重開遊戲造成的差異", "spread between launches");
			Contains(text, "| 啟動次數 | 每組至少 3 次 | A 2 次、B 2 次 | 不能判定 |", "pass table");
			Lacks(text, "錄製順序不是", "launches in ABBA order are fine");
			Lacks(text, "重開遊戲的誤差沒有算進去", "more than one launch");

			Again("ABABABABAB", (info, i) => info.LaunchId = "same", i => 1);
			text = Compare();
			Contains(text, "- A 組都來自同一次啟動：**重開遊戲的誤差沒有算進去**", "one launch");
			Contains(text, "- B 組都來自同一次啟動", "on both sides");
			Contains(text, "有一組只有 1 次啟動，不能這樣比較", "no comparison");
			Contains(Command("aa", In("*-A*")).Text, "- 全部 5 輪都來自同一次啟動", "repeated recordings too");

			// B looks faster in every recording, but only because its launches happened to differ.
			double[] level = { 1, 0.99, 0.7, 1, 1, 0.95 };
			Again("AAABBBBBBAAAAAABBB", (info, i) => info.LaunchId = "L" + i / 3, i => level[i / 3]);
			text = Compare();
			Contains(text, "**分不出來。** A 有 9 輪（3 次啟動）、B 有 9 輪（3 次啟動）。", "headline follows the launches");
			Contains(text, "- 每輪比較像有差，但以啟動為單位不成立，不算數：", "says so");
			string repeat = Command("aa", In("*-B*")).Text;
			Contains(repeat, "## 重開遊戲的差異", "repeated recordings list the spread");
			Contains(repeat, "這些輪來自 3 次啟動", "and warn in the conclusion");

			void Again(string order, Action<SessionInfo, int> session, Func<int, double> extra)
			{
				Directory.Delete(s_root, recursive: true);
				WriteRuns(order, 1, session, extra: extra);
			}
		});

		private static void WithoutLaunch() => InFolder(() => {
			WriteRuns(Abba + Abba, 0.85);
			foreach (string folder in Directory.GetDirectories(s_root, "*-A*")) {
				string meta = Path.Combine(folder, "meta.json");
				File.WriteAllText(meta, File.ReadAllText(meta).Replace("\"launch\"", "\"not_there\""));
			}
			string text = Compare();
			Contains(text, "**變快。** A 有 8 輪、B 有 8 輪。", "works as before");
			Contains(text, "- A 組：舊版錄製，沒有記錄是哪一次啟動遊戲", "noted");
			Contains(text, "有舊版錄製，沒有記錄是哪一次啟動，不能這樣比較", "no launch comparison");
			Contains(text, "還要另外確認：啟動次數、待機場景 S0", "pass rule leaves it open");
		});

		private static void Types() => InFolder(() => {
			var detail = new DetailResult { SampleEvery = 16, SampledUpdates = 10, SampledDraws = 10, Types = new() };
			detail.Types.Add(new TypeRow { Type = 700, Mod = "SomeMod", Name = "Orb", DisplayName = "a, \"b\"\nc",
				Cost = new TypeCost { AiCalls = 20, AiTicks = 20_000, DamageCalls = 20, DamageTicks = 100_000, CanHitCalls = 4000, DrawCalls = 10, DrawTicks = 5_000 } });
			detail.Types.Add(new TypeRow { IsNpc = true, Type = 1, Name = "Slime", Cost = new TypeCost { AiCalls = 10, AiTicks = 30_000 } });
			WriteRuns("AB", 1, (info, i) => {
				info.Detailed = true;
				info.Detail = detail;
			});
			(int code, string text, string error) = Command("types", In("*-A0"), In("*-B1"));
			Equal(Cli.Ok, code, "exit code " + error);
			Contains(text, "| 項目 | D1 A0 | D2 B1 |", "side by side");
			Contains(text, "- **D1 A0**：最貴的類型是 Orb（彈幕），每次更新 1.250 ms；最貴的模組是 SomeMod", "conclusion");
			Contains(text, "| 傷害判定總時間（取樣期間，ms） | 10.00 | 10.00 |", "damage time");
			Contains(text, "| 命中檢查總次數（取樣期間） | 4000 | 4000 |", "checks");
			Contains(text, "| **平均每次檢查（奈秒）** | 2500 | 2500 |", "10 ms over 4000 checks");
			Contains(text, "| Slime（NPC） | Terraria | **0.300**（0.300／0.000／0.000）", "line break in a name does not shift the rows");
			Contains(text, "| **合計** | 1.550 | 1.550 |", "sum over the mods");

			Equal(false, text.Contains("偏高"), "nothing to correct");

			// 10 sampled frames that ran 25 updates, written by the version that counted 10.
			string frames = Path.Combine(Directory.GetDirectories(s_root, "*-A0")[0], "frames.csv");
			string[] lines = File.ReadAllLines(frames);
			string[] header = lines[0].Split(',');
			for (int i = 1, left = 10; left > 0; i++) {
				string[] cells = lines[i].Split(',');
				cells[Array.IndexOf(header, "detail_sampled")] = "1";
				cells[Array.IndexOf(header, "updates")] = left-- > 5 ? "3" : "2";
				lines[i] = string.Join(',', cells);
			}
			File.WriteAllLines(frames, lines);
			(code, text, error) = Command("types", In("*-A0"), In("*-B1"));
			Equal(Cli.Ok, code, "exit code " + error);
			Contains(text, "| 取樣的更新數 | 25 | 10 |", "real updates");
			Contains(text, "| 傷害判定總時間（取樣期間，ms） | 10.00 | 10.00 |", "the measured sum stays");
			Contains(text, "| **平均每次檢查（奈秒）** | 2500 | 2500 |", "cost of one check stays");
			Contains(text, "| 命中檢查（每次更新） | 160.0 | 400.0 |", "checks per update");
			// 1.2 ms of AI and damage over 2.5 times the updates, plus 0.05 ms of drawing.
			Contains(text, "| Orb（彈幕） | SomeMod | **0.530**（0.080／0.400／0.050） | **1.250**（0.200／1.000／0.050） |", "averages");
			Contains(text, "舊版錄製（D1 A0）", "says so");

			File.Delete(Path.Combine(Directory.GetDirectories(s_root, "*-A0")[0], "types.csv"));
			Fails("缺少 types.csv", "types", In("*-A0"));
			Fails("用法", "types");
			Directory.Delete(s_root, recursive: true);
			WriteRuns("A", 1);
			Fails("不是「詳細取樣」錄製", "types", In("*-A0"));
		});

		private static void Output() => InFolder(() => {
			string user = Environment.UserName;
			WriteRuns(Abba + Abba, 0.85, (info, i) => info.Notes.Add("讀不到 C:\\Users\\" + user + "\\a.txt"));
			CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
			string text = Compare();
			Contains(text, "| 95% 信賴區間 |", "text is there");
			True(text.Contains("ms（-1") && !System.Text.RegularExpressions.Regex.IsMatch(text, @"\d,\d"), "decimal point in every culture");
			Lacks(text, user, "user name");
			Lacks(text, "C:\\", "path");
			Lacks(text, Path.GetFileName(s_root), "parent folder");

			string file = Path.Combine(s_root, "result.md");
			(int code, string shown, _) = Command("ab", In("*-A*"), In("*-B*"), "--out", file);
			Equal(Cli.Ok, code, "exit code");
			Equal("已寫入 result.md", shown.Trim(), "screen only names the file");
			Equal(text, File.ReadAllText(file), "same text in the file");
		});

		private static void BadInput() => InFolder(() => {
			WriteRuns("AB", 1);
			Fails("用法", "aa");
			Fails("用法", "ab", In("*-A*"));
			Fails("找不到符合「*-X*」", "aa", In("*-X*"));
			Fails("同時在 A 和 B 裡", "ab", In("*-A*"), In("*"));
			Fails("樣式是空的", "aa", "");
			string folder = Directory.GetDirectories(s_root, "*-A0")[0];
			File.WriteAllText(Path.Combine(folder, "frames.csv"), "frame,draw_ms,updates\n0,x,1\n");
			Fails("frames.csv 讀不懂", "aa", In("*-A*"));
			File.Delete(Path.Combine(folder, "frames.csv"));
			Fails("缺少 frames.csv", "aa", In("*-A*"));
		});

		private static void Fails(string expected, params string[] args)
		{
			(int code, string text, string error) = Command(args);
			Equal(Cli.BadInput, code, expected);
			Equal("", text, expected + ", nothing on the normal output");
			Contains(error, expected, "message");
			Lacks(error, Path.GetFileName(s_root), "message without the path");
		}

		/// <summary>One recording per letter of <paramref name="order"/>, named after its side and position.</summary>
		private static void WriteRuns(string order, double factorOfB, Action<SessionInfo, int> session = null, Action<int, int, long[]> frame = null, Func<int, double> extra = null)
		{
			var s = new Synthetic(11);
			var launches = new Dictionary<string, int>();
			for (int i = 0; i < order.Length; i++) {
				int run = i;
				SessionInfo info = Synthetic.Session(order[i].ToString() + i, i, order[i] == 'B');
				info.LaunchId = "L" + i / 4;
				session?.Invoke(info, i);
				launches.TryGetValue(info.LaunchId, out info.RecordingNumber);
				launches[info.LaunchId] = ++info.RecordingNumber;
				double factor = (order[i] == 'B' ? factorOfB : 1) * (extra?.Invoke(i) ?? 1);
				Synthetic.Write(s_root, info, s.Frames(factor, (f, row) => frame?.Invoke(run, f, row)));
			}
		}

		private static bool IsB(SessionInfo info) => info.Label[0] == 'B';

		private static string In(string patterns) => string.Join(';', patterns.Split(';').Select(p => Path.Combine(s_root, p)));

		private static string Compare(string a = "*-A*", string b = "*-B*")
		{
			(int code, string text, string error) = Command("ab", In(a), In(b));
			Equal(Cli.Ok, code, "exit code (" + error + ")");
			return text;
		}

		private static (int Code, string Text, string Error) Command(params string[] args)
		{
			var output = new StringWriter();
			var error = new StringWriter();
			return (Cli.Run(args, output, error), output.ToString(), error.ToString());
		}

		private static void InFolder(Action test)
		{
			s_root = Directory.CreateTempSubdirectory("AnalyzeTests-").FullName;
			try {
				test();
			}
			finally {
				Directory.Delete(s_root, recursive: true);
			}
		}
	}
}
