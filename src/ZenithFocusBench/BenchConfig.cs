using System.ComponentModel;
using Terraria.ModLoader.Config;

namespace ZenithFocusBench
{
	public sealed class BenchConfig : ModConfig
	{
		public override ConfigScope Mode => ConfigScope.ClientSide;

		/// <summary>Read once while loading: the extra hooks have to exist before their callers are compiled, and must not exist at all when off.</summary>
		[DefaultValue(false)]
		[ReloadRequired]
		public bool DetailedSampling;
	}
}
