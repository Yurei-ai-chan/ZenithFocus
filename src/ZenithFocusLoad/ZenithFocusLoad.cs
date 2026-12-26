using System;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

public sealed class ZenithFocusLoad : Mod
{
	public override void Load()
	{
		SafetyHooks.Install();
		HotHooks.Install(Settings.HookCount);
		Logger.Info($"Load module ready: hot hooks {HotHooks.Installed}, load globals registered {Settings.RegisterGlobals}");
	}

	public override void Unload()
	{
		Session.Stop();
		HotHooks.Uninstall();
		SafetyHooks.Uninstall();
		Spawner.Unload();
		EventLog.Unload();
		AllocLoad.Clear();
		DrawLoad.Unload();
		Subworlds.Unload();
	}

	/// <summary>Call("command", "scene s1 150") runs a /stl command and returns the reply text. Call("active") returns a bool,
	/// and Call("hot hooks") how many of these are in place.</summary>
	public override object Call(params object[] args)
	{
		if (args.Length == 2 && args[0] is "command" && args[1] is string line)
			return string.Join('\n', StlCommand.Run(line));
		if (args.Length == 1 && args[0] is "active")
			return Session.Active;
		if (args.Length == 1 && args[0] is "hot hooks")
			return HotHooks.Installed;
		return null;
	}
}
