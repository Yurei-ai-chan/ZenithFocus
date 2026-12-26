using System.Diagnostics;

namespace ZenithFocusBench
{
	/// <summary>Averages over the last full second, for the control channel's status. Main thread only.</summary>
	internal sealed class LiveWindow
	{
		private long _time;
		private long _update;
		private long _draw;
		private long _updates;
		private int _frames;

		public int Frames { get; private set; }

		public double UpdateMs { get; private set; }

		public double DrawMs { get; private set; }

		public double GameSpeed { get; private set; }

		public long Updates { get; private set; }

		public void Add(long interval, long update, long draw, long updates)
		{
			_time += interval;
			_update += update;
			_draw += draw;
			_updates += updates;
			_frames++;
			if (_time < Stopwatch.Frequency)
				return;
			double toMs = 1000.0 / Stopwatch.Frequency / _frames;
			Frames = _frames;
			UpdateMs = _update * toMs;
			DrawMs = _draw * toMs;
			Updates = _updates;
			GameSpeed = _updates / (_time / (double)Stopwatch.Frequency * 60.0);
			_time = _update = _draw = _updates = 0;
			_frames = 0;
		}
	}
}
