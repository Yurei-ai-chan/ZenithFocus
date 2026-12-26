using System;

namespace ZenithFocusBench
{
	/// <summary>
	/// Tells recordings of one game launch from those of another. Kept with the process instead of in this class, because reloading the
	/// mods replaces every static of ours while the game keeps running. Only plain framework values, so nothing holds on to an unloaded mod.
	/// </summary>
	internal static class LaunchInfo
	{
		private const string IdKey = "ZenithFocusBench.LaunchId";
		private const string CountKey = "ZenithFocusBench.RecordingCount";

		/// <summary>Random, so it says nothing about the machine or the player.</summary>
		public static string Id {
			get {
				if (AppDomain.CurrentDomain.GetData(IdKey) is string id)
					return id;
				id = Guid.NewGuid().ToString("N");
				AppDomain.CurrentDomain.SetData(IdKey, id);
				return id;
			}
		}

		/// <summary>1 for the first recording started since the game was launched. Main thread only.</summary>
		public static int NextRecordingNumber()
		{
			int number = (AppDomain.CurrentDomain.GetData(CountKey) is int count ? count : 0) + 1;
			AppDomain.CurrentDomain.SetData(CountKey, number);
			return number;
		}
	}
}
