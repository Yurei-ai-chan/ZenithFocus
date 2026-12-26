using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ZenithFocus.Shared
{
	public static class MetaJson
	{
		public const int FormatVersion = 1;

		public static readonly JsonWriterOptions WriterOptions = new() {
			Indented = true,
			// The files are read as text, never embedded in a web page.
			Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
		};

		public static void Write(Stream stream, SessionInfo info, FrameReport report, PhaseDef[] phases, double frequency)
		{
			using var w = new Utf8JsonWriter(stream, WriterOptions);
			w.WriteStartObject();
			w.WriteNumber("format", FormatVersion);
			w.WriteString("bench_version", info.BenchVersion);
			w.WriteString("scene", info.Scene);
			w.WriteString("label", info.Label);
			w.WriteString("started_at", info.StartedAt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture));
			w.WriteString("end_reason", info.EndReason);
			w.WriteBoolean("truncated", info.Truncated);
			w.WriteNumber("requested_updates", info.RequestedUpdates);
			w.WriteBoolean("detailed_sampling", info.Detailed);
			w.WriteNumber("net_mode", info.Multiplayer);
			w.WriteStartObject("launch");
			w.WriteString("id", info.LaunchId);
			w.WriteNumber("recording_number", info.RecordingNumber);
			w.WriteEndObject();
			w.WriteStartObject("external_commands");
			w.WriteBoolean("received", info.ExternalCommands > 0);
			w.WriteNumber("count", info.ExternalCommands);
			w.WriteEndObject();

			w.WriteStartObject("game");
			w.WriteString("terraria", info.GameVersion);
			w.WriteString("tmodloader", info.LoaderVersion);
			w.WriteString("tmodloader_build", info.LoaderBuild);
			w.WriteString("runtime", info.Runtime);
			w.WriteBoolean("server_gc", info.ServerGc);
			w.WriteBoolean("concurrent_gc", info.ConcurrentGc);
			w.WriteEndObject();

			w.WriteStartArray("mods");
			foreach (ModEntry mod in info.Mods) {
				w.WriteStartObject();
				w.WriteString("name", mod.Name);
				w.WriteString("version", mod.Version);
				w.WriteEndObject();
			}
			w.WriteEndArray();
			Strings(w, "frame_rate_mods", info.FrameRateMods);
			if (info.TestMods != null)
				TestMods(w, info.TestMods);
			if (info.ComputerLoad != null)
				ComputerLoad(w, info.ComputerLoad);

			w.WriteStartObject("machine");
			w.WriteString("os", info.OperatingSystem);
			w.WriteString("cpu", info.Cpu);
			w.WriteNumber("logical_processors", info.LogicalProcessors);
			w.WriteString("gpu", info.Gpu);
			w.WriteNumber("memory_bytes", info.MemoryBytes);
			w.WriteEndObject();

			w.WriteStartObject("display");
			w.WriteNumber("back_buffer_width", info.BackBufferWidth);
			w.WriteNumber("back_buffer_height", info.BackBufferHeight);
			w.WriteString("window_mode", info.WindowMode);
			w.WriteNumber("refresh_rate_hz", info.RefreshRate);
			w.WriteString("frame_skip", info.FrameSkip);
			w.WriteBoolean("vsync", info.VSync);
			w.WriteBoolean("quality_auto", info.QualityAuto);
			w.WriteString("quality_setting", info.QualitySetting);
			Number(w, "quality_now", info.QualityNow);
			w.WriteString("lighting_mode", info.LightingMode);
			w.WriteBoolean("background", info.BackgroundEnabled);
			w.WriteNumber("wave_quality", info.WaveQuality);
			w.WriteBoolean("heat_distortion", info.HeatDistortion);
			Number(w, "zoom", info.Zoom);
			Number(w, "ui_scale", info.UiScale);
			w.WriteEndObject();

			w.WriteStartObject("measurement");
			w.WriteNumber("stopwatch_frequency", (long)frequency);
			Number(w, "timestamp_ns", info.TimestampNs);
			Number(w, "phase_enter_exit_ns", info.PhasePairNs);
			w.WriteString("main_thread_cpu_source", info.MainThreadSource);
			w.WriteNumber("recorder_allocated_bytes", info.RecorderAllocatedBytes);
			Number(w, "recorder_ms_per_frame", report.RecorderMeanMs);
			Number(w, "recorder_ms_max", report.RecorderMaxMs);
			w.WriteString("blocking_load_ms_note", "lower bound: loads finished directly on the main thread are counted but not timed");
			w.WriteEndObject();

			w.WriteStartArray("hooks");
			foreach (HookStatus hook in info.Hooks) {
				w.WriteStartObject();
				w.WriteString("target", hook.Target);
				w.WriteString("phase", hook.Phase);
				w.WriteBoolean("installed", hook.Installed);
				if (hook.Error.Length > 0)
					w.WriteString("error", hook.Error);
				w.WriteNumber("hits", hook.Hits);
				w.WriteBoolean("expected_in_world", hook.ExpectedInWorld);
				w.WriteEndObject();
			}
			w.WriteEndArray();

			w.WriteStartArray("patched_functions");
			foreach (PatchOwners patch in info.Patches) {
				w.WriteStartObject();
				w.WriteString("function", patch.Function);
				w.WriteBoolean("found", patch.Found);
				Strings(w, "detours", patch.Detours);
				Strings(w, "il_edits", patch.IlEdits);
				w.WriteEndObject();
			}
			w.WriteEndArray();

			Results(w, report, phases);
			if (info.Detail != null)
				Detail(w, info.Detail, frequency);
			Strings(w, "notes", info.Notes);
			w.WriteEndObject();
		}

		/// <summary>tools/ab-report.py and tools/scenes.ps1 read this.</summary>
		private static void TestMods(Utf8JsonWriter w, TestModCounts counts)
		{
			w.WriteStartObject("added_by_our_test_mods");
			w.WriteBoolean("load_globals_registered", counts.LoadGlobals > 0);
			w.WriteNumber("load_globals", counts.LoadGlobals);
			if (counts.HotHooks is int hooks)
				w.WriteNumber("hot_hooks", hooks);
			else
				w.WriteNull("hot_hooks");
			w.WriteStartArray("global_types");
			foreach (GlobalTypeCount mod in counts.Own) {
				w.WriteStartObject();
				w.WriteString("mod", mod.Mod);
				w.WriteNumber("npc", mod.Npc);
				w.WriteNumber("projectile", mod.Projectile);
				w.WriteEndObject();
			}
			w.WriteEndArray();
			w.WriteEndObject();
			w.WriteStartObject("global_types_of_all_other_mods");
			w.WriteNumber("npc", counts.Others.Npc);
			w.WriteNumber("projectile", counts.Others.Projectile);
			w.WriteEndObject();
		}

		/// <summary>tools/ab-report.py reads this.</summary>
		private static void ComputerLoad(Utf8JsonWriter w, ComputerLoad load)
		{
			w.WriteStartObject("computer_load");
			Number(w, "seconds", load.Seconds);
			Number(w, "clock_mhz_base", Math.Round(load.ClockBaseMhz));
			Number(w, "clock_mhz_start", Math.Round(load.ClockStartMhz));
			Number(w, "clock_mhz_end", Math.Round(load.ClockEndMhz));
			Number(w, "busy_cores", load.AllCores);
			Number(w, "busy_cores_game", load.GameCores);
			Number(w, "busy_cores_antivirus", load.AntivirusCores);
			Number(w, "busy_cores_other", load.OtherCores);
			w.WriteEndObject();
		}

		private static void Results(Utf8JsonWriter w, FrameReport r, PhaseDef[] phases)
		{
			w.WriteStartObject("results");
			w.WriteNumber("frames_recorded", r.TotalFrames);
			w.WriteNumber("frames_analysed", r.Frames);
			w.WriteNumber("paused_frames", r.PausedFrames);
			w.WriteNumber("menu_frames", r.MenuFrames);
			w.WriteNumber("unfocused_frames", r.UnfocusedFrames);
			Number(w, "seconds", r.Seconds);
			w.WriteNumber("updates", r.Updates);
			Number(w, "game_speed", r.GameSpeed);
			Number(w, "busy_ms_mean", r.BusyMean);
			Number(w, "busy_ms_median", r.BusyMedian);
			Number(w, "busy_ms_p99", r.BusyP99);
			Number(w, "busy_ms_worst_1_percent_mean", r.BusyWorst1);
			Number(w, "update_ms_mean", r.UpdateMean);
			Number(w, "draw_ms_mean", r.DrawMean);
			Number(w, "main_thread_busy_share", r.BusyShare);
			if (r.MainCpuShare >= 0)
				Number(w, "main_thread_cpu_share", r.MainCpuShare);
			Number(w, "bad_frame_limit_ms", r.BadLimitMs);
			w.WriteNumber("bad_frames", r.BadFrames);
			w.WriteNumber("normal_frames", r.NormalFrames);
			w.WriteBoolean("difference_valid", r.HasDelta);
			Number(w, "unattributed_share", r.UnattributedShare);
			w.WriteNumber("phase_mismatches", r.Mismatches);
			w.WriteStartArray("phases");
			for (int p = 0; p < phases.Length && p < r.Phases.Length; p++) {
				PhaseStat s = r.Phases[p];
				w.WriteStartObject();
				w.WriteString("id", phases[p].Id);
				w.WriteString("label", phases[p].Label);
				w.WriteString("group", GroupName(phases[p].Group));
				w.WriteBoolean("extra", phases[p].IsExtra);
				Number(w, "all_ms", s.AllMs);
				Number(w, "bad_ms", s.BadMs);
				Number(w, "normal_ms", s.NormalMs);
				if (r.HasDelta)
					Number(w, "difference_ms", s.DeltaMs);
				w.WriteEndObject();
			}
			w.WriteEndArray();
			w.WriteEndObject();
		}

		private static void Detail(Utf8JsonWriter w, DetailResult d, double frequency)
		{
			w.WriteStartObject("detail");
			w.WriteNumber("sample_every", d.SampleEvery);
			w.WriteNumber("sampled_updates", d.SampledUpdates);
			w.WriteStartObject("hook_cost_ns");
			Number(w, "measured_total", d.Cost.Full);
			Number(w, "measured_inside", d.Cost.Inside);
			Number(w, "not_sampled", d.Cost.Pass);
			Number(w, "count_only", d.Cost.Count);
			w.WriteEndObject();
			Group(w, "projectiles", d.Projectiles, d, frequency);
			Group(w, "npcs", d.Npcs, d, frequency);
			Probe(w, "projectile_damage", d.ProjectileDamage, DetailResult.CorrectedMs(d.ProjectileDamage, 0, d.CanHitCalls, d.Cost, frequency), frequency);
			w.WriteNumber("can_hit_npc_with_proj_calls", d.CanHitCalls);
			w.WriteNumber("sampled_draws", d.SampledDraws);
			Probe(w, "npc_draw", d.NpcDraw, DetailResult.CorrectedMs(d.NpcDraw, 0, 0, d.Cost, frequency), frequency);
			Probe(w, "projectile_draw", d.ProjectileDraw, DetailResult.CorrectedMs(d.ProjectileDraw, 0, 0, d.Cost, frequency), frequency);
			if (d.Types != null) {
				w.WriteNumber("types_seen", d.Types.Count);
				w.WriteBoolean("type_sums_match", TypeTable.Mismatches(d, frequency).Count == 0);
			}
			w.WriteEndObject();
		}

		private static void Group(Utf8JsonWriter w, string name, DetailGroup g, DetailResult d, double frequency)
		{
			w.WriteStartObject(name);
			w.WriteNumber("expected_calls", g.ExpectedCalls);
			w.WriteNumber("pre_ai_true", g.PreAITrue);
			Probe(w, "loader_function", g.Outer, DetailResult.OuterMs(g, d.Cost, frequency), frequency);
			Probe(w, "pre_ai", g.PreAI, DetailResult.CorrectedMs(g.PreAI, 0, 0, d.Cost, frequency), frequency);
			Probe(w, "ai", g.AI, DetailResult.CorrectedMs(g.AI, 0, 0, d.Cost, frequency), frequency);
			Probe(w, "post_ai", g.PostAI, DetailResult.CorrectedMs(g.PostAI, 0, 0, d.Cost, frequency), frequency);
			Number(w, "giant_function_raw_ms", DetailResult.GiantRawMs(g, frequency));
			Number(w, "giant_function_corrected_ms", DetailResult.GiantMs(g, d.Cost, frequency));
			w.WriteEndObject();
		}

		private static void Probe(Utf8JsonWriter w, string name, DetailProbe probe, double correctedMs, double frequency)
		{
			w.WriteStartObject(name);
			w.WriteNumber("calls", probe.Calls);
			Number(w, "raw_ms", DetailResult.RawMs(probe, frequency));
			Number(w, "corrected_ms", correctedMs);
			w.WriteEndObject();
		}

		private static string GroupName(PhaseGroup group) => group switch {
			PhaseGroup.Update => "update",
			PhaseGroup.Draw => "draw",
			_ => "outside",
		};

		private static void Strings(Utf8JsonWriter w, string name, List<string> values)
		{
			w.WriteStartArray(name);
			foreach (string value in values)
				w.WriteStringValue(value);
			w.WriteEndArray();
		}

		// JSON has no NaN or infinity, and four decimals are already below the clock's resolution.
		private static void Number(Utf8JsonWriter w, string name, double value) =>
			w.WriteNumber(name, double.IsFinite(value) ? Math.Round(value, 4) : 0);
	}
}
