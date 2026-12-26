using System;
using System.ComponentModel;
using Terraria.ModLoader;
using Terraria.ModLoader.Config;

namespace ZenithFocusLoad;

public sealed class LoadConfig : ModConfig
{
	public override ConfigScope Mode => ConfigScope.ClientSide;

	[DefaultValue(0)]
	[Range(0, HotHooks.Max)]
	[ReloadRequired]
	public int HookCount;

	// Off by default: even while they do nothing, they add eight calls to every hit check and so favour hit-filter.
	[DefaultValue(false)]
	[ReloadRequired]
	public bool RegisterGlobals;
}

/// <summary>Load-time settings. Environment variables win over the config so scripted runs need no config edits.</summary>
internal static class Settings
{
	public static int HookCount => Math.Clamp(Env("STL_HOOKS") ?? ModContent.GetInstance<LoadConfig>()?.HookCount ?? 0, 0, HotHooks.Max);

	public static bool RegisterGlobals => Env("STL_GLOBALS") is int v ? v != 0 : ModContent.GetInstance<LoadConfig>()?.RegisterGlobals ?? false;

	private static int? Env(string name) => int.TryParse(Environment.GetEnvironmentVariable(name), out int v) ? v : null;
}
