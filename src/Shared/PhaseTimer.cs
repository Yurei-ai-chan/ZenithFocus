using System;

namespace ZenithFocus.Shared
{
	/// <summary>
	/// Attributes every tick of a frame to exactly one phase, so the self times of all phases always add up to the frame total.
	/// Never allocates after construction. Not thread safe: use it from one thread only.
	/// </summary>
	public sealed class PhaseTimer
	{
		public const int MaxDepth = 32;

		private readonly long[] _self;
		private readonly int[] _stack = new int[MaxDepth];
		private readonly long[] _rootTicks;
		private readonly long[] _rootStart;
		private readonly int[] _rootDepth;
		private int _depth;
		private int _current;
		private long _last;
		private int _mismatches;

		public PhaseTimer(int phaseCount, int rootCount)
		{
			_self = new long[phaseCount];
			_rootTicks = new long[rootCount];
			_rootStart = new long[rootCount];
			_rootDepth = new int[rootCount];
			_depth = 1;
		}

		public int PhaseCount => _self.Length;

		/// <summary>Unbalanced enters and exits seen since <see cref="BeginFrame"/>.</summary>
		public int Mismatches => _mismatches;

		public int Depth => _depth;

		/// <summary>The latest time handed in.</summary>
		public long LastTime => _last;

		public long SelfTicks(int phase) => _self[phase];

		/// <summary>Time inside a root, nested phases included.</summary>
		public long RootTicks(int root) => _rootTicks[root];

		public void BeginFrame(long now, int basePhase)
		{
			Array.Clear(_self, 0, _self.Length);
			Array.Clear(_rootTicks, 0, _rootTicks.Length);
			Array.Clear(_rootDepth, 0, _rootDepth.Length);
			_mismatches = 0;
			_depth = 1;
			_stack[0] = basePhase;
			_current = basePhase;
			_last = now;
		}

		public void EndFrame(long now)
		{
			Charge(now);
			if (_depth != 1) {
				_mismatches++;
				_depth = 1;
				_current = _stack[0];
			}
		}

		/// <summary>Changes what time outside every phase is charged to, from now on.</summary>
		public void SetBase(int phase, long now)
		{
			Charge(now);
			_stack[0] = phase;
			if (_depth == 1)
				_current = phase;
		}

		/// <summary>Returns a mark that must be handed to <see cref="Exit"/>.</summary>
		public int Enter(int phase, long now)
		{
			Charge(now);
			int mark = _depth;
			// Past the limit the time stays with the enclosing phase; the depth still counts so exits line up.
			if (mark < MaxDepth) {
				_stack[mark] = phase;
				_current = phase;
			}
			else {
				_mismatches++;
			}
			_depth = mark + 1;
			return mark;
		}

		/// <summary>Leaves the phase entered at <paramref name="mark"/>, dropping anything left open inside it.</summary>
		public void Exit(int mark, long now)
		{
			Charge(now);
			if (mark < 1 || mark >= _depth) {
				_mismatches++;
				return;
			}
			if (_depth != mark + 1)
				_mismatches++;
			PopTo(mark);
		}

		/// <summary>For begin/end callbacks that cannot carry a mark: leaves the innermost open <paramref name="phase"/>.</summary>
		public void ExitPhase(int phase, long now)
		{
			Charge(now);
			for (int i = Math.Min(_depth, MaxDepth) - 1; i >= 1; i--) {
				if (_stack[i] != phase)
					continue;
				if (i != _depth - 1)
					_mismatches++;
				PopTo(i);
				return;
			}
			_mismatches++;
		}

		public int EnterRoot(int phase, int root, long now)
		{
			if (_rootDepth[root]++ == 0)
				_rootStart[root] = now;
			return Enter(phase, now);
		}

		public void ExitRoot(int mark, int root, long now)
		{
			Exit(mark, now);
			if (_rootDepth[root] > 0 && --_rootDepth[root] == 0)
				_rootTicks[root] += now - _rootStart[root];
		}

		private void Charge(long now)
		{
			_self[_current] += now - _last;
			_last = now;
		}

		private void PopTo(int depth)
		{
			_depth = depth;
			_current = _stack[Math.Min(depth, MaxDepth) - 1];
		}
	}
}
