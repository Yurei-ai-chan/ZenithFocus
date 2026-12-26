namespace ZenithFocus.Shared
{
	public enum PhaseGroup
	{
		/// <summary>Inside the frame but outside the update and draw roots.</summary>
		Outside,
		Update,
		Draw,
	}

	public sealed class PhaseDef
	{
		public PhaseDef(string id, string label, PhaseGroup group, bool remainder = false, bool idle = false, bool extra = false)
		{
			Id = id;
			Label = label;
			Group = group;
			IsRemainder = remainder;
			IsIdle = idle;
			IsExtra = extra;
		}

		/// <summary>Column name in the CSV.</summary>
		public string Id { get; }

		public string Label { get; }

		public PhaseGroup Group { get; }

		/// <summary>Holds whatever no named phase claimed.</summary>
		public bool IsRemainder { get; }

		/// <summary>Waiting, not work.</summary>
		public bool IsIdle { get; }

		/// <summary>Added on top of the phases the specification lists.</summary>
		public bool IsExtra { get; }
	}
}
