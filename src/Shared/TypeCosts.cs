using System;
using System.Runtime.CompilerServices;

namespace ZenithFocus.Shared
{
	/// <summary>What all entities of one type cost during the sampled updates and draws. Times are Stopwatch ticks.</summary>
	public struct TypeCost
	{
		/// <summary>Entities alive when their update phase started, summed over the sampled updates.</summary>
		public long Present;
		public long AiCalls;
		public long AiTicks;
		/// <summary>Calls of the measured hooks inside the AI, needed to subtract what they cost.</summary>
		public long InnerCalls;
		public long ModAiCalls;
		public long ModAiTicks;
		public long DamageCalls;
		public long DamageTicks;
		public long CanHitCalls;
		public long DrawCalls;
		public long DrawTicks;
		/// <summary>The part of the AI and damage time that ran inside another measured call and is already in that call's time.</summary>
		public long NestedTicks;
		/// <summary>The same for drawing.</summary>
		public long NestedDrawTicks;

		public readonly bool IsEmpty => Present == 0 && AiCalls == 0 && ModAiCalls == 0 && DamageCalls == 0 && CanHitCalls == 0 && DrawCalls == 0;
	}

	public enum TypePart
	{
		Ai,
		ModAi,
		Damage,
		Draw,
	}

	/// <summary>
	/// Books measured calls to the type an entity had when its outermost call began: the game swaps the type field while the vanilla AI runs,
	/// and an AI may turn its entity into something else. Never allocates after construction. Not thread safe.
	/// </summary>
	public sealed class TypeLedger
	{
		/// <summary>Counts open calls across the ledgers sharing it, so time is not added up twice when one kind of entity runs another.</summary>
		public sealed class OpenCalls
		{
			internal int Count;
		}

		/// <summary>Returned by <see cref="Enter"/> and handed to <see cref="Exit"/>.</summary>
		public struct Scope
		{
			internal TypePart Part;
			internal object PreviousEntity;
			internal int PreviousType;
			internal int Owner;
			internal bool Nested;
		}

		private readonly TypeCost[] _types;
		private readonly OpenCalls _open;
		private readonly int[] _depth = new int[4];
		private object _entity;
		private int _type;
		private int _aiOwner;

		public TypeLedger(int typeCount, OpenCalls open)
		{
			_types = new TypeCost[Math.Max(1, typeCount)];
			_open = open;
		}

		public int TypeCount => _types.Length;

		public ref readonly TypeCost this[int type] => ref _types[type];

		public void CountPresent(int type) => _types[Known(type)].Present++;

		/// <summary>One of the smaller measured hooks inside the AI ran.</summary>
		public void CountInner(object entity, int type) => _types[TypeOf(entity, type)].InnerCalls++;

		public void CountHit(object entity, int type) => _types[TypeOf(entity, type)].CanHitCalls++;

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public Scope Enter(TypePart part, object entity, int type)
		{
			int own = TypeOf(entity, type);
			var scope = new Scope { Part = part, PreviousEntity = _entity, PreviousType = _type, Owner = own };
			_entity = entity;
			_type = own;
			ref TypeCost cost = ref _types[own];
			bool outermost = _depth[(int)part]++ == 0;
			switch (part) {
				case TypePart.Ai:
					cost.AiCalls++;
					if (outermost)
						_aiOwner = own;
					break;
				case TypePart.ModAi:
					cost.ModAiCalls++;
					cost.InnerCalls++;
					// Has to land where the enclosing AI time lands, or that type's remainder would be wrong.
					if (_depth[(int)TypePart.Ai] > 0)
						scope.Owner = _aiOwner;
					return scope;
				case TypePart.Damage:
					cost.DamageCalls++;
					break;
				case TypePart.Draw:
					cost.DrawCalls++;
					break;
			}
			if (outermost)
				scope.Nested = _open.Count++ > 0;
			return scope;
		}

		[MethodImpl(MethodImplOptions.AggressiveOptimization)]
		public void Exit(in Scope scope, long ticks)
		{
			_entity = scope.PreviousEntity;
			_type = scope.PreviousType;
			// A nested call of the same function is already inside the outer one's time.
			if (--_depth[(int)scope.Part] != 0)
				return;
			ref TypeCost cost = ref _types[scope.Owner];
			switch (scope.Part) {
				case TypePart.Ai:
					cost.AiTicks += ticks;
					break;
				case TypePart.ModAi:
					cost.ModAiTicks += ticks;
					return;
				case TypePart.Damage:
					cost.DamageTicks += ticks;
					break;
				case TypePart.Draw:
					cost.DrawTicks += ticks;
					break;
			}
			_open.Count--;
			if (!scope.Nested)
				return;
			if (scope.Part == TypePart.Draw)
				cost.NestedDrawTicks += ticks;
			else
				cost.NestedTicks += ticks;
		}

		private int TypeOf(object entity, int type) => ReferenceEquals(entity, _entity) && entity != null ? _type : Known(type);

		// Type 0 is "nothing" for both kinds, so it can hold whatever does not fit.
		private int Known(int type) => (uint)type < (uint)_types.Length ? type : 0;
	}
}
