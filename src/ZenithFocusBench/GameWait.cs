using System;
using System.Globalization;

namespace ZenithFocusBench
{
	/// <summary>
	/// A wait of the control channel. In seconds a fight is further on when the game runs faster, so it can also count updates
	/// of the world: then the same number is the same moment at every speed.
	/// </summary>
	/// <remarks>
	/// wait:3 are seconds, wait:1260u are updates from now on, and wait:@1260u goes on 1260 updates after the last mark. That
	/// one does not add up what other commands and programs take in between.
	/// </remarks>
	internal sealed class GameWait
	{
		public const string Prefix = "wait:";

		/// <summary>Without any update for that long the world is paused, or nobody draws it.</summary>
		private const long StandstillMs = 10_000;

		/// <summary>At full speed one update takes a sixtieth of a second. This allows for an eighth of that.</summary>
		private const double LongestMsPerUpdate = 8 * 1000 / 60.0;

		private readonly bool _seconds;
		private readonly uint _begin;
		private readonly long _updates, _until;
		private uint _last;
		private long _lastMs;

		private GameWait(bool seconds, uint begin, long updates, long until, uint now, long ms) =>
			(_seconds, _begin, _updates, _until, _last, _lastMs) = (seconds, begin, updates, until, now, ms);

		/// <summary>Like 420u. Nothing else counts as a number of updates.</summary>
		public static bool TryParseUpdates(string text, out int updates)
		{
			updates = 0;
			return text.Length > 1 && text[^1] is 'u' or 'U' && int.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.None, CultureInfo.InvariantCulture, out updates) && updates > 0;
		}

		/// <param name="now">Updates of the world so far.</param>
		/// <param name="mark">What that was at the last mark, or null.</param>
		/// <param name="ms">Any clock in milliseconds.</param>
		/// <returns>Null when there is nothing to wait for, and then <paramref name="problem"/> says why.</returns>
		public static GameWait Parse(string line, uint now, uint? mark, long ms, out string problem)
		{
			problem = null;
			string text = line.Substring(Prefix.Length).Trim();
			if (double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double seconds) && seconds <= 3600)
				return new GameWait(true, now, 0, ms + (long)(seconds * 1000), now, ms);
			bool fromMark = text.StartsWith('@');
			if (!TryParseUpdates(fromMark ? text.Substring(1) : text, out int updates))
				problem = "wrong_wait";
			else if (fromMark && mark == null)
				problem = "no_mark";
			if (problem != null)
				return null;
			uint begin = fromMark ? mark.Value : now;
			long left = updates - (long)unchecked(now - begin);
			if (left < 0) {
				problem = "too_late_by_" + -left + "u";
				return null;
			}
			return new GameWait(false, begin, updates, ms + StandstillMs + (long)(left * LongestMsPerUpdate), now, ms);
		}

		/// <summary>Between two frames. It is also over when it can never end well, and then <paramref name="problem"/> says why.</summary>
		public bool IsOver(uint now, long ms, bool inWorld, out string problem)
		{
			problem = null;
			if (_seconds)
				return ms >= _until;
			if (!inWorld)
				problem = "world_closed";
			else if (unchecked(now - _begin) >= _updates)
				return true;
			else if (now != _last)
				(_last, _lastMs) = (now, ms);
			else if (ms - _lastMs >= StandstillMs)
				problem = "world_stands_still";
			if (problem == null && ms >= _until)
				problem = "timeout";
			return problem != null;
		}
	}
}
