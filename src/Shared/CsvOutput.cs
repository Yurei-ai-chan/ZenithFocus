using System;
using System.Globalization;
using System.IO;

namespace ZenithFocus.Shared
{
	/// <summary>Comma separated, one header line, '.' as the decimal separator whatever the machine's region settings are.</summary>
	public static class CsvOutput
	{
		public static void WriteFrames(TextWriter writer, FrameBuffer frames, PhaseDef[] phases, double frequency)
		{
			var line = new Line(writer);
			line.Text("frame").Text("t_ms").Text("interval_ms").Text("total_ms").Text("busy_ms").Text("update_ms").Text("draw_ms");
			foreach (PhaseDef phase in phases)
				line.Text(phase.Id + "_ms");
			line.Text("updates").Text("in_menu").Text("paused").Text("unfocused").Text("fixed_step").Text("detail_sampled").Text("phase_mismatches")
				.Text("gc_pause_ms").Text("gc0").Text("gc1").Text("gc2").Text("alloc_main_bytes").Text("alloc_all_bytes")
				.Text("jit_methods").Text("jit_ms").Text("jit_main_ms").Text("lock_contentions").Text("blocking_loads").Text("blocking_load_ms")
				.Text("npcs").Text("projectiles").Text("dusts").Text("gores").Text("items").Text("estimated_ai_calls").Text("recorder_ms");
			line.End();

			double toMs = 1000.0 / frequency;
			for (int i = 0; i < frames.Count; i++) {
				line.Integer(i)
					.Ms(frames.Get(i, FrameCol.StartTicks) * toMs)
					.Ms(frames.Get(i, FrameCol.IntervalTicks) * toMs)
					.Ms(frames.Get(i, FrameCol.TotalTicks) * toMs)
					.Ms(FrameAnalyzer.BusyTicks(frames, i) * toMs)
					.Ms(frames.Get(i, FrameCol.UpdateTicks) * toMs)
					.Ms(frames.Get(i, FrameCol.DrawTicks) * toMs);
				for (int p = 0; p < phases.Length; p++)
					line.Ms(frames.PhaseTicks(i, p) * toMs);
				line.Integer(frames.Get(i, FrameCol.Updates))
					.Flag(frames.Has(i, FrameFlag.Menu))
					.Flag(frames.Has(i, FrameFlag.Paused))
					.Flag(frames.Has(i, FrameFlag.Unfocused))
					.Flag(frames.Has(i, FrameFlag.FixedStep))
					.Flag(frames.Has(i, FrameFlag.DetailSampled))
					.Integer(frames.Get(i, FrameCol.Mismatches))
					.Ms(frames.Get(i, FrameCol.GcPauseSpan) / 10000.0)
					.Integer(frames.Get(i, FrameCol.Gc0))
					.Integer(frames.Get(i, FrameCol.Gc1))
					.Integer(frames.Get(i, FrameCol.Gc2))
					.Integer(frames.Get(i, FrameCol.AllocMain))
					.Integer(frames.Get(i, FrameCol.AllocAll))
					.Integer(frames.Get(i, FrameCol.JitMethods))
					.Ms(frames.Get(i, FrameCol.JitSpan) / 10000.0)
					.Ms(frames.Get(i, FrameCol.JitMainSpan) / 10000.0)
					.Integer(frames.Get(i, FrameCol.LockContentions))
					.Integer(frames.Get(i, FrameCol.BlockingLoads))
					.Ms(frames.Get(i, FrameCol.BlockingLoadSpan) / 10000.0)
					.Integer(frames.Get(i, FrameCol.Npcs))
					.Integer(frames.Get(i, FrameCol.Projectiles))
					.Integer(frames.Get(i, FrameCol.Dusts))
					.Integer(frames.Get(i, FrameCol.Gores))
					.Integer(frames.Get(i, FrameCol.Items))
					.Integer(frames.Get(i, FrameCol.AiCalls))
					.Ms(frames.Get(i, FrameCol.RecorderTicks) * toMs);
				line.End();
			}
		}

		/// <summary>Leaves a cell empty when the value could not be read.</summary>
		public static void WriteSeconds(TextWriter writer, SecondsBuffer seconds, double frequency)
		{
			var line = new Line(writer);
			line.Text("t_ms").Text("span_ms").Text("main_thread_cpu_ms").Text("process_cpu_ms").Text("working_set_bytes");
			line.End();
			double toMs = 1000.0 / frequency;
			for (int i = 0; i < seconds.Count; i++) {
				line.Ms(seconds.TimeTicks[i] * toMs).Ms(seconds.SpanTicks[i] * toMs);
				CpuCell(line, seconds.MainCpuSpan[i]);
				CpuCell(line, seconds.ProcessCpuSpan[i]);
				line.Integer(seconds.WorkingSet[i]);
				line.End();
			}
		}

		/// <summary>
		/// One line per entity type, most expensive first. "per_update" and "per_draw" columns are averages without the cost of the measuring;
		/// call counts and "raw" columns are sums over the whole recording, exactly as measured.
		/// </summary>
		public static void WriteTypes(TextWriter writer, DetailResult d, double frequency)
		{
			var line = new Line(writer);
			line.Text("kind").Text("type").Text("mod").Text("name").Text("display_name").Text("average_present")
				.Text("total_ms_per_update").Text("ai_ms_per_update").Text("mod_ai_ms_per_update").Text("other_ai_ms_per_update").Text("damage_ms_per_update").Text("draw_ms_per_draw")
				.Text("ai_calls").Text("mod_ai_calls").Text("damage_calls").Text("can_hit_calls").Text("draw_calls")
				.Text("ai_raw_ms").Text("mod_ai_raw_ms").Text("damage_raw_ms").Text("draw_raw_ms").Text("nested_raw_ms").Text("nested_draw_raw_ms")
				.Text("sampled_updates").Text("sampled_draws");
			line.End();
			double toMs = 1000.0 / frequency;
			foreach (TypeRow row in TypeTable.Rank(d, frequency)) {
				TypeFigures f = TypeTable.Figures(row, d, frequency);
				TypeCost c = row.Cost;
				line.Text(row.IsNpc ? "npc" : "projectile").Integer(row.Type).Quoted(row.Mod).Quoted(row.Name).Quoted(row.DisplayName).Ms(f.Present)
					.Small(f.TotalMs).Small(f.AiMs).Small(f.ModAiMs).Small(f.OtherAiMs).Small(f.DamageMs).Small(f.DrawMs)
					.Integer(c.AiCalls).Integer(c.ModAiCalls).Integer(c.DamageCalls).Integer(c.CanHitCalls).Integer(c.DrawCalls)
					.Ms(c.AiTicks * toMs).Ms(c.ModAiTicks * toMs).Ms(c.DamageTicks * toMs).Ms(c.DrawTicks * toMs).Ms(c.NestedTicks * toMs).Ms(c.NestedDrawTicks * toMs)
					.Integer(d.SampledUpdates).Integer(d.SampledDraws);
				line.End();
			}
		}

		private static void CpuCell(Line line, long span)
		{
			if (span < 0)
				line.Text("");
			else
				line.Ms(span / 10000.0);
		}

		private sealed class Line
		{
			private readonly TextWriter _writer;
			private readonly char[] _cell = new char[64];
			private bool _first = true;

			public Line(TextWriter writer) => _writer = writer;

			public Line Text(string value)
			{
				Separate();
				_writer.Write(value);
				return this;
			}

			public Line Integer(long value)
			{
				Separate();
				value.TryFormat(_cell, out int length, default, CultureInfo.InvariantCulture);
				_writer.Write(_cell, 0, length);
				return this;
			}

			public Line Ms(double value) => Number(value, "0.####");

			/// <summary>Averages per update are often far below a microsecond.</summary>
			public Line Small(double value) => Number(value, "0.######");

			/// <summary>For text from outside, which may contain anything.</summary>
			public Line Quoted(string value)
			{
				if (value.AsSpan().IndexOfAny("\",\r\n") < 0)
					return Text(value);
				return Text("\"" + value.Replace("\"", "\"\"") + "\"");
			}

			private Line Number(double value, string format)
			{
				Separate();
				value.TryFormat(_cell, out int length, format, CultureInfo.InvariantCulture);
				_writer.Write(_cell, 0, length);
				return this;
			}

			public Line Flag(bool value) => Text(value ? "1" : "0");

			public void End()
			{
				_writer.Write('\n');
				_first = true;
			}

			private void Separate()
			{
				if (!_first)
					_writer.Write(',');
				_first = false;
			}
		}
	}
}
