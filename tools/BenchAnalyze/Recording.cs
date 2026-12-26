using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using ZenithFocus.Shared;
using ZenithFocusBench;

namespace BenchAnalyze
{
	/// <summary>A problem the user can fix. The message never holds a path.</summary>
	internal sealed class InputError : Exception
	{
		public InputError(string message) : base(message)
		{
		}
	}

	/// <summary>One recording folder, reduced to the numbers that count as one sample.</summary>
	internal sealed class Recording
	{
		// frames.csv is written in milliseconds with four decimals, so 100 ns steps read it back exactly.
		private const double Frequency = 10_000_000;

		/// <summary>For reading more files only; it must never be printed.</summary>
		public string Location { get; init; }
		public string Folder { get; init; }
		/// <summary>Short name used in the report, such as "A3".</summary>
		public string Id { get; set; }
		public DateTime StartedAt { get; init; }
		public string Scene { get; init; }
		public string Label { get; init; }
		public bool Detailed { get; init; }
		public bool Truncated { get; init; }
		public bool QualityAuto { get; init; }
		public Dictionary<string, string> Settings { get; } = new();
		public Dictionary<string, string> Mods { get; } = new();
		/// <summary>Mods that hook or edit each of the watched functions.</summary>
		public Dictionary<string, string> Patches { get; } = new();
		public string[] Notes { get; init; }
		/// <summary>Which start of the game this came from; null in recordings made before that was written down.</summary>
		public string Launch { get; init; }
		public int NumberInLaunch { get; init; }
		/// <summary>Every frame: for speed and for whatever is counted over time.</summary>
		public FrameReport Report { get; init; }
		/// <summary>Only the frames that ran a game update. On a screen above 60 Hz the others just draw, and a slower game has fewer of them.</summary>
		public FrameReport Updating { get; init; }
		/// <summary>Game updates in the frames marked as sampled. More than one per frame when a mod lets the game catch up.</summary>
		public long SampledUpdates { get; init; }
		public PhaseDef[] Phases { get; init; }
		public double WorkingSetPeak { get; init; }

		public static Recording Load(string path)
		{
			string folder = Path.GetFileName(path);
			foreach (string file in new[] { "meta.json", "frames.csv", "seconds.csv" })
				if (!File.Exists(Path.Combine(path, file)))
					throw new InputError(folder + "：缺少 " + file);
			string reading = "meta.json";
			try {
				using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(path, reading)));
				JsonElement meta = document.RootElement;
				if (meta.GetProperty("format").GetInt32() != MetaJson.FormatVersion)
					throw new InputError(folder + "：meta.json 的格式版本不是 " + MetaJson.FormatVersion);
				reading = "frames.csv";
				FrameBuffer frames = ReadFrames(File.ReadAllLines(Path.Combine(path, reading)), out PhaseDef[] phases);
				reading = "seconds.csv";
				string[] seconds = File.ReadAllLines(Path.Combine(path, reading));
				int workingSet = Array.IndexOf(seconds[0].Split(','), "working_set_bytes");
				reading = "meta.json";
				bool hasLaunch = meta.TryGetProperty("launch", out JsonElement launch) && launch.GetProperty("id").GetString().Length > 0;

				var r = new Recording {
					Location = path,
					Folder = folder,
					StartedAt = DateTime.Parse(meta.GetProperty("started_at").GetString(), CultureInfo.InvariantCulture),
					Scene = meta.GetProperty("scene").GetString(),
					Label = meta.GetProperty("label").GetString(),
					Detailed = meta.GetProperty("detailed_sampling").GetBoolean(),
					Truncated = meta.GetProperty("truncated").GetBoolean(),
					QualityAuto = meta.GetProperty("display").GetProperty("quality_auto").GetBoolean(),
					Notes = Strings(meta.GetProperty("notes")),
					Launch = hasLaunch ? launch.GetProperty("id").GetString() : null,
					NumberInLaunch = hasLaunch ? launch.GetProperty("recording_number").GetInt32() : 0,
					Report = FrameAnalyzer.Analyze(frames, null, phases, Frequency),
					Updating = FrameAnalyzer.Analyze(WithUpdate(frames), null, phases, Frequency),
					SampledUpdates = Enumerable.Range(0, frames.Count).Where(i => frames.Has(i, FrameFlag.DetailSampled)).Sum(i => frames.Get(i, FrameCol.Updates)),
					Phases = phases,
					WorkingSetPeak = seconds.Skip(1).Select(line => Number(line.Split(',')[workingSet])).DefaultIfEmpty().Max(),
				};
				foreach (string name in new[] { "scene", "net_mode", "bench_version" })
					r.Settings[name] = Text(meta.GetProperty(name));
				foreach (string section in new[] { "game", "machine", "display" })
					foreach (JsonProperty p in meta.GetProperty(section).EnumerateObject())
						r.Settings[p.Name] = Text(p.Value);
				foreach (JsonElement mod in meta.GetProperty("mods").EnumerateArray())
					r.Mods[mod.GetProperty("name").GetString()] = mod.GetProperty("version").GetString();
				foreach (JsonElement patch in meta.GetProperty("patched_functions").EnumerateArray()) {
					var owners = Strings(patch.GetProperty("detours")).Concat(Strings(patch.GetProperty("il_edits")));
					r.Patches[patch.GetProperty("function").GetString()] = string.Join("、", owners.DefaultIfEmpty("沒有"));
				}
				if (r.Report.Frames == 0 || r.Report.Updates == 0)
					throw new InputError(folder + "：沒有可以分析的幀（整段都在暫停或選單中）");
				return r;
			}
			catch (Exception e) when (e is not InputError) {
				// The original message can hold a path.
				throw new InputError(folder + "：" + reading + " 讀不懂（" + e.GetType().Name + "）");
			}
		}

		/// <summary>Copies the frames that ran at least one update, the same test the game mod's summary uses.</summary>
		public static FrameBuffer WithUpdate(FrameBuffer all)
		{
			var some = new FrameBuffer(all.Count, all.PhaseCount);
			var timer = new PhaseTimer(all.PhaseCount, 0);
			for (int i = 0; i < all.Count; i++) {
				if (all.Get(i, FrameCol.Updates) == 0)
					continue;
				for (int column = 0; column < FrameCol.Count; column++)
					some.Row[column] = all.Get(i, column);
				Commit(some, timer, p => all.PhaseTicks(i, p));
			}
			return some;
		}

		/// <summary>A timer is the only way to hand phase times to the shared buffer.</summary>
		private static void Commit(FrameBuffer frames, PhaseTimer timer, Func<int, long> phaseTicks)
		{
			long now = 0;
			timer.BeginFrame(now, 0);
			for (int p = 0; p < frames.PhaseCount; p++) {
				timer.SetBase(p, now);
				now += phaseTicks(p);
			}
			timer.EndFrame(now);
			frames.Commit(timer);
		}

		private static FrameBuffer ReadFrames(string[] lines, out PhaseDef[] phases)
		{
			string[] header = lines[0].Split(',');
			int firstPhase = Array.IndexOf(header, "draw_ms") + 1;
			phases = header[firstPhase..Array.IndexOf(header, "updates")].Select(name => {
				string id = name[..^"_ms".Length];
				return Array.Find(BenchPhases.All, p => p.Id == id) ?? new PhaseDef(id, id, PhaseGroup.Outside);
			}).ToArray();

			var frames = new FrameBuffer(lines.Length, phases.Length);
			var timer = new PhaseTimer(phases.Length, 0);
			foreach (string line in lines.Skip(1)) {
				string[] cells = line.Split(',');
				long[] row = frames.Row;
				row[FrameCol.IntervalTicks] = Ticks("interval_ms");
				row[FrameCol.UpdateTicks] = Ticks("update_ms");
				row[FrameCol.DrawTicks] = Ticks("draw_ms");
				row[FrameCol.Updates] = Integer("updates");
				row[FrameCol.Flags] = Integer("in_menu") * FrameFlag.Menu | Integer("paused") * FrameFlag.Paused | Integer("unfocused") * FrameFlag.Unfocused
					| Integer("detail_sampled") * FrameFlag.DetailSampled;
				row[FrameCol.GcPauseSpan] = Ticks("gc_pause_ms");
				row[FrameCol.AllocAll] = Integer("alloc_all_bytes");
				row[FrameCol.JitMethods] = Integer("jit_methods");
				row[FrameCol.JitMainSpan] = Ticks("jit_main_ms");
				row[FrameCol.Npcs] = Integer("npcs");
				row[FrameCol.Projectiles] = Integer("projectiles");
				row[FrameCol.Dusts] = Integer("dusts");
				row[FrameCol.AiCalls] = Integer("estimated_ai_calls");
				Commit(frames, timer, p => ToTicks(cells[firstPhase + p]));

				string Cell(string name) => cells[Array.IndexOf(header, name)];
				long Integer(string name) => long.Parse(Cell(name), CultureInfo.InvariantCulture);
				long Ticks(string name) => ToTicks(Cell(name));
			}
			return frames;
		}

		private static long ToTicks(string ms) => (long)Math.Round(Number(ms) * Frequency / 1000);

		private static double Number(string text) => double.Parse(text, CultureInfo.InvariantCulture);

		private static string[] Strings(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()).ToArray();

		private static string Text(JsonElement value) => value.ValueKind switch {
			JsonValueKind.True => "開",
			JsonValueKind.False => "關",
			_ => value.ToString(),
		};
	}
}
