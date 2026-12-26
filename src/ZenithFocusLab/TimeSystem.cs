using System;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using ReLogic.Content;
using ZenithFocus;
using Terraria;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocusLab;

/// <summary>Runs /stlab time, types, walk and hooks. The hooks move in PostUpdateInput, like those of the other experiments.</summary>
public sealed class TimeSystem : ModSystem
{
	private static TimeRun s_run;

	internal static object Current => s_run;

	/// <summary>What ZenithFocus said about its patches before the hooks went in.</summary>
	private static string s_patches;

	/// <summary>Returns the answer to the command. The result comes later, in the chat and in the log.</summary>
	internal static string StartMethods(string[] args)
	{
		int seconds = Seconds(ref args, 5);
		if (args.Length == 0)
			return "write /stlab time Type::Method, more methods if you like, and for how many seconds";
		if (WhyNot() is { } reason)
			return reason;

		Type[] types = [.. ModLoader.Mods.Select(mod => mod.Code).Concat([typeof(Main).Assembly, typeof(Vector2).Assembly, typeof(IAsset).Assembly])
			.Where(assembly => assembly != null).Distinct().SelectMany(AssemblyManager.GetLoadableTypes)];
		object guard = PatchSwitch.FindGuard();
		if (MethodRun.Create(args, types, guard, seconds, out string problem) is not { } run)
			return problem;
		Begin(run, guard);
		return $"{(problem == null ? "" : $"LEFT OUT: {problem}. ")}measuring for {seconds} s. The game stops for a moment first. If another thread should call one of these methods at that moment, the game can crash, and nobody can know that beforehand.";
	}

	/// <summary>The same for the ranking of types.</summary>
	internal static string StartTypes(string[] args)
	{
		int seconds = Seconds(ref args, 10);
		if (args.Length > 0)
			return "write /stlab types and for how many seconds";
		if (WhyNot() is { } reason)
			return reason;
		object guard = PatchSwitch.FindGuard();
		// Hooks around a method do not bother ZenithFocus, but the marks are edits.
		string[] watching = guard == null ? [] : [.. TypeTimer.Inside.SelectMany(method => PatchSwitch.Watching(guard, method)).Distinct()];
		Begin(new TypeRun(seconds, watching.Length == 0 ? null : $"{string.Join(", ", watching)} would turn itself off for good", ThreadCount.PauseAis), guard);
		return $"measuring all projectiles and NPCs for {seconds} s. The game stops for a moment first.";
	}

	/// <summary>The same for the walk over the globals. Its hooks go around methods, which does not bother ZenithFocus.</summary>
	internal static string StartWalk(string[] args)
	{
		int seconds = Seconds(ref args, 5);
		if (args.Length > 0)
			return "write /stlab walk and for how many seconds";
		if (WhyNot() is { } reason)
			return reason;
		Begin(new WalkRun(seconds), PatchSwitch.FindGuard());
		return $"walking over the globals of all NPCs and projectiles for {seconds} s, in every update for one hook. The game stops for a moment first.";
	}

	/// <summary>The same for the scenes of mods: their music, backgrounds and screen effects.</summary>
	internal static string StartScenes(string[] args)
	{
		int seconds = Seconds(ref args, 10);
		if (args.Length > 0)
			return "write /stlab scenes and for how many seconds";
		if (WhyNot() is { } reason)
			return reason;
		object guard = PatchSwitch.FindGuard();
		if (guard != null && PatchSwitch.Watching(guard, SceneTimer.Update) is { Length: > 0 } patches)
			return $"{string.Join(", ", patches)} would turn itself off for good. Turn that off in the settings and reload mods first";
		Begin(new SceneRun(LoaderManager.Get<SceneEffectLoader>(), method => guard == null || PatchSwitch.Watching(guard, method).Length == 0, seconds), guard);
		return $"measuring every scene for {seconds} s. The game stops for a moment first.";
	}

	/// <summary>The same for the layers of the interface.</summary>
	internal static string StartLayers(string[] args)
	{
		int seconds = Seconds(ref args, 10);
		if (args.Length > 0)
			return "write /stlab layers and for how many seconds";
		if (WhyNot() is { } reason)
			return reason;
		object guard = PatchSwitch.FindGuard();
		if (guard != null && new[] { LayerRun.Interface, LayerRun.Modify, LayerTimer.Draw }.SelectMany(method => PatchSwitch.Watching(guard, method)).Distinct().ToArray() is { Length: > 0 } patches)
			return $"{string.Join(", ", patches)} would turn itself off for good. Turn that off in the settings and reload mods first";
		Begin(new LayerRun(seconds), guard);
		return $"measuring every layer of the interface for {seconds} s. The game stops for a moment first.";
	}

	/// <summary>The same for all overrides of one hook.</summary>
	internal static string StartHooks(string[] args)
	{
		int seconds = Seconds(ref args, 10);
		if (args.Length != 1)
			return "write /stlab hooks NPC.PostAI, or another hook, and for how many seconds";
		if (HookTimer.Find(args[0], out string problem) is not { } loader)
			return problem;
		if (!TimeRun.IsKeptVisible(loader))
			return $"{loader.Name} may have been copied into its callers, and then it could not be seen. Start the game with STLAB_HOOKS=1 (dev-launch.ps1 -LabHooks). Without that only PreAI, AI and PostAI work, and ResetEffects and UpdateLifeRegen of NPCs";
		if (WhyNot() is { } reason)
			return reason;
		object guard = PatchSwitch.FindGuard();
		if (guard != null && PatchSwitch.Watching(guard, loader) is { Length: > 0 } patches)
			return $"{MethodNames.Describe(loader)} is watched by {string.Join(", ", patches)}, which would turn itself off for good. Turn that off in the settings and reload mods first";
		Begin(new HookRun(loader, seconds), guard);
		return $"measuring every override of {loader.Name} for {seconds} s. The game stops for a moment first, and once more after a quarter of the time.";
	}

	private static int Seconds(ref string[] args, int usual)
	{
		if (args.Length == 0 || !int.TryParse(args[^1], out int given))
			return usual;
		args = args[..^1];
		return Math.Clamp(given, 1, 300);
	}

	private static string WhyNot() => s_run != null || PixelCompare.IsRunning ? "another measurement is still running" : HookMoment.IsSafe ? null : LabCommand.NotNow;

	private static void Begin(TimeRun run, object guard)
	{
		s_patches = guard == null ? null : PatchSwitch.Statuses(guard);
		s_run = run;
	}

	// Here nothing has called these methods yet. No hook moves, but this stays as it is until the game is closed. For more
	// than these few it would make the whole game a little slower, so a launch has to ask for that.
	public override void PostSetupContent()
	{
		TimeRun.KeepVisible([TypeTimer.ProjectileAi, TypeTimer.NpcAi, .. TypeTimer.Inside, .. GlobalWalk.Methods, LayerRun.Modify]);
		if (Environment.GetEnvironmentVariable("STLAB_HOOKS") != "1")
			return;
		TimeRun.KeepVisible(HookTimer.All);
		Mod.Logger.Warn("STLAB_HOOKS=1: /stlab hooks can time every hook, and the game is a little slower than usual. Do not compare frame rates of this launch with others.");
	}

	/// <summary>Only where hooks may move.</summary>
	internal static void Stop()
	{
		s_run?.Abort();
		s_run = null;
		MethodTimer.RemoveAll();
		TypeTimer.Remove();
		GlobalWalk.Remove();
		HookTimer.Remove();
		LayerTimer.Remove();
		SceneTimer.Remove();
	}

	public override void PostUpdateInput()
	{
		if (s_run == null || s_run.Update(Say, Mod.Logger.Info))
			return;
		s_run = null;
		if (s_patches != null && PatchSwitch.FindGuard() is { } guard && PatchSwitch.Statuses(guard) is var now && now != s_patches)
			Say($"ZenithFocus reacted to our hooks. Before: {s_patches}. Now: {now}");
	}

	public override void PostUpdateEverything() => s_run?.CountUpdate();

	// This is the thread that saves the world.
	public override void OnWorldUnload() => s_run?.Cancel();

	private void Say(string line)
	{
		Mod.Logger.Info(line);
		Main.NewText(line);
	}
}
