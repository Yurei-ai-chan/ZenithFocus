using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using ZenithFocus.Shared;
using ZenithFocusBench;
using static SharedTests.Check;

namespace SharedTests
{
	internal static class OutputTests
	{
		public static void Run()
		{
			Check.Run("csv: numbers do not follow the region settings", CsvCulture);
			Check.Run("csv: header and rows have the same number of cells", CsvShape);
			Check.Run("csv: unreadable cpu time is an empty cell", CsvSeconds);
			Check.Run("json: valid, and safe against odd values", Json);
			Check.Run("json: launch and external commands", JsonLaunch);
			Check.Run("json: what our test mods add", JsonTestMods);
			Check.Run("json: load of the computer", JsonComputerLoad);
			Check.Run("load of the computer", SystemLoadHere);
			Check.Run("launch: one random id, numbers count up", Launch);
			Check.Run("summary: sections in order, region independent", Summary);
			Check.Run("summary: warnings", Warnings);
			Check.Run("privacy: paths and user names are removed", Privacy);
			Check.Run("privacy: folder name parts", FolderNames);
			Check.Run("phases: table matches the constants", PhaseTable);
		}

		private static void InCulture(string name, Action action)
		{
			CultureInfo before = CultureInfo.CurrentCulture;
			try {
				CultureInfo.CurrentCulture = new CultureInfo(name);
				action();
			}
			finally {
				CultureInfo.CurrentCulture = before;
			}
		}

		private static string FramesCsv(Frames f)
		{
			var writer = new StringWriter(CultureInfo.CurrentCulture);
			CsvOutput.WriteFrames(writer, f.Buffer, Frames.Phases, Frames.Frequency);
			return writer.ToString();
		}

		private static void CsvCulture()
		{
			Frames f = new Frames(4).Add(npcs: 1.5, tiles: 1234.5678, interval: 2000).Add(npcs: 0.1239);
			string expected = FramesCsv(f);
			// Decimal comma, a non-ASCII minus sign, and native digits.
			foreach (string culture in new[] { "de-DE", "sv-SE", "ar-SA", "fa-IR", "zh-TW" }) {
				InCulture(culture, () => {
					if (culture == "de-DE")
						Equal("1,5", 1.5.ToString(), "the test really runs with a decimal comma");
					Equal(expected, FramesCsv(f), culture);
				});
			}
			Contains(expected, ",1234.568,", "decimal point, no grouping");
			Contains(expected, ",0.124,", "microsecond clock");
		}

		private static void CsvShape()
		{
			string[] lines = FramesCsv(new Frames(4).Add(npcs: 1).Add(npcs: 2)).Split('\n');
			Equal(4, lines.Length, "header, two rows, trailing newline");
			int cells = lines[0].Split(',').Length;
			Equal(cells, lines[1].Split(',').Length, "row 0");
			Equal(cells, lines[2].Split(',').Length, "row 1");
			string[] header = lines[0].Split(','), row = lines[2].Split(',');
			Equal("2", row[Array.IndexOf(header, "npcs_ms")], "phase column");
			Equal("2", row[Array.IndexOf(header, "busy_ms")], "busy column");
			Equal("16", row[Array.IndexOf(header, "t_ms")], "time column");
			Equal(header.Length, new System.Collections.Generic.HashSet<string>(header).Count, "unique names");
		}

		private static void CsvSeconds()
		{
			var s = new SecondsBuffer(4);
			s.Add(1_000_500, 1_000_500, 9_995_000, -1, 123456789012);
			var writer = new StringWriter();
			CsvOutput.WriteSeconds(writer, s, Frames.Frequency);
			Equal("t_ms,span_ms,main_thread_cpu_ms,process_cpu_ms,working_set_bytes\n1000.5,1000.5,999.5,,123456789012\n", writer.ToString(), "text");
		}

		private static SessionInfo SampleInfo()
		{
			var info = new SessionInfo {
				Scene = "manual", Label = "測試 \"標籤\"", StartedAt = new DateTime(2026, 7, 20, 1, 2, 3), EndReason = "按下快捷鍵", GameVersion = "1.4.4.9",
				LoaderVersion = "2026.10", Cpu = "CPU", Gpu = "GPU", MemoryBytes = 34359738368, QualityNow = double.NaN, QualitySetting = "高",
				FrameSkip = "關", LightingMode = "彩色", RefreshRate = 144, BackBufferWidth = 1920, BackBufferHeight = 1080, MainThreadSource = "main_thread",
				Detail = new DetailResult { SampleEvery = 16, SampledUpdates = 2 },
			};
			info.Mods.Add(new ModEntry("ExampleMod", "1.2.3"));
			info.RequestedUpdates = 420;
			info.TestMods = new TestModCounts { LoadGlobals = 32, HotHooks = 64, Others = new GlobalTypeCount("", 340, 111) };
			info.TestMods.Own.Add(new GlobalTypeCount("ZenithFocusLoad", 17, 18));
			info.Hooks.Add(new HookStatus { Target = "Main.DrawNPCs", Phase = "draw_npcs", Installed = true, Hits = 5, ExpectedInWorld = true });
			var patch = new PatchOwners { Function = "NPC.VanillaAI", Found = true };
			patch.Detours.Add("ExampleMod");
			info.Patches.Add(patch);
			return info;
		}

		private static void Json()
		{
			InCulture("de-DE", () => {
				Frames f = new Frames(4).Add(npcs: 1.5).Add(npcs: 21.25);
				using var stream = new MemoryStream();
				MetaJson.Write(stream, SampleInfo(), f.Analyze(), Frames.Phases, Frames.Frequency);
				using JsonDocument doc = JsonDocument.Parse(stream.ToArray());
				JsonElement root = doc.RootElement;
				Equal("測試 \"標籤\"", root.GetProperty("label").GetString(), "text survives");
				Equal("2026-07-20T01:02:03", root.GetProperty("started_at").GetString(), "date");
				Near(0, root.GetProperty("display").GetProperty("quality_now").GetDouble(), "NaN became 0");
				Near(21.25, root.GetProperty("results").GetProperty("phases")[Frames.Npcs].GetProperty("bad_ms").GetDouble(), "number");
				Equal("ExampleMod", root.GetProperty("patched_functions")[0].GetProperty("detours")[0].GetString(), "patch owner");
				Equal(2, root.GetProperty("detail").GetProperty("sampled_updates").GetInt32(), "detail");
			});
		}

		private static JsonElement Meta(SessionInfo info)
		{
			using var stream = new MemoryStream();
			MetaJson.Write(stream, info, new Frames(2).Add(npcs: 1).Analyze(), Frames.Phases, Frames.Frequency);
			using JsonDocument doc = JsonDocument.Parse(stream.ToArray());
			return doc.RootElement.Clone();
		}

		private static void JsonTestMods()
		{
			SessionInfo info = SampleInfo();
			JsonElement root = Meta(info), added = root.GetProperty("added_by_our_test_mods");
			Equal(true, added.GetProperty("load_globals_registered").GetBoolean(), "registered");
			Equal(32, added.GetProperty("load_globals").GetInt32(), "how many");
			Equal(64, added.GetProperty("hot_hooks").GetInt32(), "hot hooks");
			Equal("ZenithFocusLoad 17 18", string.Join(", ", added.GetProperty("global_types").EnumerateArray().Select(mod => mod.GetProperty("mod") + " " + mod.GetProperty("npc") + " " + mod.GetProperty("projectile"))), "by mod");
			Equal("340 111", root.GetProperty("global_types_of_all_other_mods").GetProperty("npc") + " " + root.GetProperty("global_types_of_all_other_mods").GetProperty("projectile"), "others");
			info.TestMods.LoadGlobals = 0;
			info.TestMods.HotHooks = null;
			added = Meta(info).GetProperty("added_by_our_test_mods");
			Equal(false, added.GetProperty("load_globals_registered").GetBoolean(), "not registered");
			Equal(JsonValueKind.Null, added.GetProperty("hot_hooks").ValueKind, "not known");
			Equal(420, root.GetProperty("requested_updates").GetInt32(), "length");
			// Nothing at all is better than a zero that nobody has counted.
			info.TestMods = null;
			Equal(false, Meta(info).TryGetProperty("added_by_our_test_mods", out _), "could not be counted");
		}

		private static void JsonComputerLoad()
		{
			SessionInfo info = SampleInfo();
			Equal(false, Meta(info).TryGetProperty("computer_load", out _), "not known");
			info.ComputerLoad = new ComputerLoad { Seconds = 7.5, ClockBaseMhz = 3301, ClockStartMhz = 4449.6, ClockEndMhz = 2400, AllCores = 5.25, GameCores = 2.5, AntivirusCores = 1.75, OtherCores = 1 };
			Equal("seconds 7.5, clock_mhz_base 3301, clock_mhz_start 4450, clock_mhz_end 2400, busy_cores 5.25, busy_cores_game 2.5, busy_cores_antivirus 1.75, busy_cores_other 1",
				string.Join(", ", Meta(info).GetProperty("computer_load").EnumerateObject().Select(each => each.Name + " " + each.Value.GetRawText())), "only numbers");
		}

		/// <summary>The real thing, on this computer.</summary>
		private static void SystemLoadHere()
		{
			Equal(true, SystemLoad.IsAntivirus("msmpeng.exe") && !SystemLoad.IsAntivirus("scanner.exe"), "which one is by name");
			if (!OperatingSystem.IsWindows())
				return;
			SystemLoad first = SystemLoad.Look();
			long end = Environment.TickCount64 + 1000;
			while (Environment.TickCount64 < end) {
			}
			var watch = System.Diagnostics.Stopwatch.StartNew();
			SystemLoad last = SystemLoad.Look();
			double took = watch.Elapsed.TotalMilliseconds;
			ComputerLoad load = SystemLoad.Between(first, last);
			string text = $"{load.Seconds:0.00} s, {load.ClockStartMhz:0} and {load.ClockEndMhz:0} of {load.ClockBaseMhz:0} MHz, {load.AllCores:0.00} cores busy: {load.GameCores:0.00} by us, {load.AntivirusCores:0.00} antivirus, {load.OtherCores:0.00} others. One look takes {took:0.0} ms";
			Console.WriteLine("  " + text);
			True(load.GameCores is > 0.5 and < 1.6, "this one loop: " + text);
			True(load.AllCores > load.GameCores - 0.1 && load.AllCores <= Environment.ProcessorCount + 0.1, "all: " + text);
			True(Math.Abs(load.GameCores + load.AntivirusCores + load.OtherCores - load.AllCores) < 0.1, "they add up: " + text);
			True(load.ClockBaseMhz is > 500 and < 8000 && load.ClockEndMhz is > 500 and < 8000, "clock: " + text);
			Equal(null, SystemLoad.Between(null, last), "one look is not enough");
		}

		private static void JsonLaunch()
		{
			SessionInfo info = SampleInfo();
			info.LaunchId = "0123456789abcdef0123456789abcdef";
			info.RecordingNumber = 3;
			JsonElement root = Meta(info);
			Equal("0123456789abcdef0123456789abcdef", root.GetProperty("launch").GetProperty("id").GetString(), "id");
			Equal(3, root.GetProperty("launch").GetProperty("recording_number").GetInt32(), "number");
			Equal(false, root.GetProperty("external_commands").GetProperty("received").GetBoolean(), "none received");
			Equal(0, root.GetProperty("external_commands").GetProperty("count").GetInt32(), "none counted");
			info.ExternalCommands = 2;
			root = Meta(info);
			Equal(true, root.GetProperty("external_commands").GetProperty("received").GetBoolean(), "received");
			Equal(2, root.GetProperty("external_commands").GetProperty("count").GetInt32(), "counted");
		}

		private static void Launch()
		{
			string id = LaunchInfo.Id;
			True(Guid.TryParseExact(id, "N", out Guid guid) && guid != Guid.Empty, "a plain random id");
			Equal('4', id[12], "random kind, not one made from the clock or the network card");
			Equal(id, LaunchInfo.Id, "stays the same");
			Equal(1, LaunchInfo.NextRecordingNumber(), "first");
			Equal(2, LaunchInfo.NextRecordingNumber(), "second");
		}

		private static void Summary()
		{
			var f = new Frames(400);
			for (int i = 0; i < 100; i++)
				f.Add(updateOther: 0.2, npcs: 3, drawOther: 0.2, tiles: 4);
			for (int i = 0; i < 20; i++)
				f.Add(updateOther: 0.2, npcs: 15, drawOther: 0.2, tiles: 6, interval: 25, gcMs: 1);
			FrameReport r = f.Analyze();
			string text = SummaryText.Write(SampleInfo(), r, Frames.Phases, Frames.Frequency);
			InCulture("de-DE", () => Equal(text, SummaryText.Write(SampleInfo(), r, Frames.Phases, Frames.Frequency), "same text in another region"));
			int last = -1;
			foreach (string heading in new[] { "## 1. 遊戲速度", "## 2. 壞幀的時間花在哪", "## 3. 更新與繪製", "## 4. 記憶體回收", "## 5. 警告" }) {
				int at = text.IndexOf(heading, StringComparison.Ordinal);
				True(at > last, heading + " in order");
				last = at;
			}
			Contains(text, "| 更新：NPC | 15.00 | 70.1% | 3.00 | +12.00 |", "largest row");
			Contains(text, "**20 幀（16.7%）**", "bad frame count");
			Contains(text, "| 記憶體回收暫停（GC） | 20／20（100.0%） | 0／100（0.0%） |", "overlap");
			True(text.IndexOf("更新：NPC |", StringComparison.Ordinal) < text.IndexOf("繪製：圖磚＊ |", StringComparison.Ordinal), "sorted by difference");
		}

		private static void Warnings()
		{
			SessionInfo info = SampleInfo();
			info.QualityAuto = true;
			info.Truncated = true;
			info.Hooks.Add(new HookStatus { Target = "Main.DrawDust", Installed = false });
			info.Hooks.Add(new HookStatus { Target = "Main.DrawGore", Installed = true, ExpectedInWorld = true });
			FrameReport r = new Frames(4).Add(npcs: 1, flags: FrameFlag.Unfocused, mismatches: 3, jitMainMs: 5).Analyze();
			string all = string.Join("\n", SummaryText.BuildWarnings(info, r, Frames.Phases));
			Contains(all, "畫質設定是「自動」", "quality");
			Contains(all, "註冊了 32 個空的全域類別", "load globals");
			info.TestMods.LoadGlobals = 0;
			Lacks(string.Join("\n", SummaryText.BuildWarnings(info, r, Frames.Phases)), "全域類別", "without them");
			Contains(all, "1 幀視窗不在最上層", "focus");
			Contains(all, "大量新編譯", "compile");
			Contains(all, "到達上限", "truncated");
			Contains(all, "配對錯亂 3 次", "mismatch");
			Contains(all, "`Main.DrawDust` 沒有裝上", "missing hook");
			Contains(all, "`Main.DrawGore` 整場沒有被呼叫", "silent hook");
			Lacks(all, "Main.DrawNPCs", "a working hook is not mentioned");
		}

		private static void Privacy()
		{
			var p = new PrivacyFilter("someuser", @"D:\Games Dir\save folder", @"C:\Users\someuser\");
			string text = p.Clean(@"Could not find file 'C:\Users\someuser\My Docs\a b.txt'.");
			Equal("Could not find file <path>.", text, "quoted path with spaces");
			Equal("open <path> failed", p.Clean(@"open D:\Games Dir\save folder\x\y.txt failed").Replace(@"<path>\x\y.txt", "<path>"), "known folder with spaces");
			Lacks(p.Clean(@"at C:/Users/other/file.cs:line 3"), "other", "unknown forward slash path");
			Lacks(p.Clean(@"d:\games dir\SAVE FOLDER\z"), "games", "case does not matter");
			Lacks(p.Clean("hello SomeUser"), "someuser", "bare user name");
			Lacks(p.Clean(@"\\server\share\someuser"), "server", "network path");
			Lacks(p.Clean("/home/abc/x.txt"), "abc", "linux home");
			Equal("speed 3/4 a/b", p.Clean("speed 3/4 a/b"), "ordinary slashes survive");
			Equal("", p.Clean(null), "null");
			Equal("no change", new PrivacyFilter(null, null, "", "/").Clean("no change"), "empty settings");
			string described = p.Describe(new FileNotFoundException(@"missing 'C:\Users\someuser\a.txt'"));
			Equal("FileNotFoundException: missing <path>", described, "exception");
		}

		private static void FolderNames()
		{
			Equal("月亮領主_第2次", PrivacyFilter.FileNamePart(" 月亮領主 第2次 "), "spaces");
			Equal("a_b", PrivacyFilter.FileNamePart(@"..\..\a:/*b"), "path characters");
			Equal("", PrivacyFilter.FileNamePart(@"..\/"), "nothing left");
			Equal("", PrivacyFilter.FileNamePart(null), "null");
			Equal(40, PrivacyFilter.FileNamePart(new string('x', 200)).Length, "length limit");
		}

		private static void PhaseTable()
		{
			Equal(BenchPhases.Count, BenchPhases.All.Length, "count");
			var ids = new System.Collections.Generic.HashSet<string>();
			foreach (PhaseDef phase in BenchPhases.All)
				True(ids.Add(phase.Id), "duplicate " + phase.Id);
			Equal("wait", BenchPhases.All[BenchPhases.Wait].Id, "wait");
			Equal("present", BenchPhases.All[BenchPhases.Present].Id, "present");
			Equal("update_other", BenchPhases.All[BenchPhases.UpdateOther].Id, "update other");
			Equal("update_audio", BenchPhases.All[BenchPhases.Audio].Id, "audio");
			Equal("draw_other", BenchPhases.All[BenchPhases.DrawOther].Id, "draw other");
			Equal("draw_filters", BenchPhases.All[BenchPhases.Filters].Id, "filters");
			Equal("post_draw_tiles", BenchPhases.All[BenchPhases.PostDrawTiles].Id, "last");
			for (int i = 0; i < BenchPhases.Count; i++) {
				PhaseGroup expected = i < BenchPhases.UpdateOther ? PhaseGroup.Outside : i < BenchPhases.DrawOther ? PhaseGroup.Update : PhaseGroup.Draw;
				Equal(expected, BenchPhases.All[i].Group, "group of " + BenchPhases.All[i].Id);
			}
		}
	}
}
