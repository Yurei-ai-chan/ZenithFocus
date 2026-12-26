using System;
using System.Collections.Generic;
using System.IO;
using BenchAnalyze;
using ZenithFocus.Shared;
using ZenithFocusBench;

namespace AnalyzeTests
{
	/// <summary>Made-up recordings. Frames follow each other closely, and every recording has a level of its own, as in real ones.</summary>
	internal sealed class Synthetic
	{
		public const double Frequency = 10_000_000;
		private static readonly DateTime Start = new(2026, 1, 2, 3, 4, 5);

		private readonly Random _random;

		public Synthetic(int seed) => _random = new Random(seed);

		public int FrameCount = 300;
		/// <summary>Relative standard deviation between recordings.</summary>
		public double RunNoise = 0.012;
		/// <summary>Adds a frame that only draws whenever there is time left, as on a screen above 60 Hz.</summary>
		public bool FastScreen;

		public double Gauss() => Math.Sqrt(-2 * Math.Log(1 - _random.NextDouble())) * Math.Cos(2 * Math.PI * _random.NextDouble());

		/// <param name="factor">1 is the baseline, 0.9 takes 10 % less time.</param>
		public FrameBuffer Frames(double factor, Action<int, long[]> change = null)
		{
			var frames = new FrameBuffer(FrameCount * 2, BenchPhases.Count);
			var timer = new PhaseTimer(BenchPhases.Count, 0);
			double level = factor * (1 + RunNoise * Gauss());
			double wander = Gauss();
			for (int i = 0; i < FrameCount; i++) {
				wander = 0.95 * wander + 0.31 * Gauss();
				long update = Ticks(level * (9 + 0.5 * wander)), draw = Ticks(level * 4.3), tiles = Ticks(i % 4 == 0 ? level * (6 + 0.3 * Gauss()) : 0.3);
				long used = update + draw + tiles + Ticks(0.5), slot = Ticks(1000 / 60.0);
				bool drawAgain = FastScreen && used + Ticks(1) < slot;
				long[] row = frames.Row;
				Array.Clear(row);
				row[FrameCol.UpdateTicks] = update;
				row[FrameCol.DrawTicks] = draw + tiles;
				row[FrameCol.IntervalTicks] = drawAgain ? used : Math.Max(slot, used);
				row[FrameCol.Updates] = 1;
				row[FrameCol.GcPauseSpan] = i % 30 == 0 ? Ticks(1.5 + 0.02 * Gauss()) : 0;
				row[FrameCol.AllocAll] = 240_000 + _random.Next(1000);
				row[FrameCol.Npcs] = 116;
				row[FrameCol.Projectiles] = 355;
				row[FrameCol.Dusts] = 2900;
				row[FrameCol.AiCalls] = 560;
				change?.Invoke(i, row);
				timer.BeginFrame(0, BenchPhases.Projectiles);
				timer.SetBase(BenchPhases.DrawProjectiles, update);
				timer.SetBase(BenchPhases.TileCache, update + draw);
				timer.EndFrame(update + draw + tiles);
				frames.Commit(timer);
				if (!drawAgain)
					continue;
				Array.Clear(row);
				row[FrameCol.UpdateTicks] = Ticks(0.03);
				row[FrameCol.DrawTicks] = Ticks(1);
				row[FrameCol.IntervalTicks] = slot - used;
				row[FrameCol.AllocAll] = 50_000;
				timer.BeginFrame(0, BenchPhases.UpdateOther);
				timer.SetBase(BenchPhases.DrawProjectiles, Ticks(0.03));
				timer.EndFrame(Ticks(1.03));
				frames.Commit(timer);
			}
			return frames;
		}

		/// <summary>The same as reading a written recording, without the files.</summary>
		public Recording InMemory(double factor, int position, string launch = null)
		{
			FrameBuffer frames = Frames(factor);
			return new Recording {
				Folder = "synthetic",
				Id = "",
				StartedAt = Start.AddMinutes(position),
				Scene = "s1",
				Notes = Array.Empty<string>(),
				Launch = launch,
				Report = FrameAnalyzer.Analyze(frames, null, BenchPhases.All, Frequency),
				Updating = FrameAnalyzer.Analyze(Recording.WithUpdate(frames), null, BenchPhases.All, Frequency),
				Phases = BenchPhases.All,
				WorkingSetPeak = 1e9,
			};
		}

		public static SessionInfo Session(string label, int position, bool withZenithFocus)
		{
			var info = new SessionInfo {
				Scene = "s1", Label = label, StartedAt = Start.AddMinutes(position), EndReason = "手動停止", GameVersion = "1.4.4.9", Cpu = "CPU", Gpu = "GPU",
				BackBufferWidth = 1920, BackBufferHeight = 1080, RefreshRate = 60, FrameSkip = "關", QualitySetting = "高", BenchVersion = "0.1.0",
			};
			info.Mods.Add(new ModEntry("ZenithFocusBench", "0.1.0"));
			if (withZenithFocus)
				info.Mods.Add(new ModEntry("ZenithFocus", "0.1.0"));
			var patch = new PatchOwners { Function = "NPC.VanillaAI", Found = true };
			if (withZenithFocus)
				patch.IlEdits.Add("ZenithFocus");
			info.Patches.Add(patch);
			return info;
		}

		/// <summary>Uses the game mod's own writers, so a change of format breaks these tests.</summary>
		public static string Write(string root, SessionInfo info, FrameBuffer frames)
		{
			string folder = Path.Combine(root, info.StartedAt.ToString("yyyyMMdd-HHmmss") + "-s1-" + info.Label);
			Directory.CreateDirectory(folder);
			var seconds = new SecondsBuffer(4);
			seconds.Add(Ticks(1000), Ticks(1000), -1, Ticks(900), 900_000_000);
			seconds.Add(Ticks(2000), Ticks(1000), Ticks(800), Ticks(900), 1_000_000_000);
			using (var writer = new StreamWriter(Path.Combine(folder, "frames.csv")))
				CsvOutput.WriteFrames(writer, frames, BenchPhases.All, Frequency);
			using (var writer = new StreamWriter(Path.Combine(folder, "seconds.csv")))
				CsvOutput.WriteSeconds(writer, seconds, Frequency);
			if (info.Detail != null)
				using (var writer = new StreamWriter(Path.Combine(folder, "types.csv")))
					CsvOutput.WriteTypes(writer, info.Detail, Frequency);
			using FileStream meta = File.Create(Path.Combine(folder, "meta.json"));
			MetaJson.Write(meta, info, FrameAnalyzer.Analyze(frames, seconds, BenchPhases.All, Frequency), BenchPhases.All, Frequency);
			return folder;
		}

		private static long Ticks(double ms) => (long)Math.Round(ms * Frequency / 1000);
	}
}
