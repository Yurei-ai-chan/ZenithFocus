using System;
using System.Linq;
using System.Reflection;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>/stlab layers: what the interface takes in every frame, by layer, and by mod for the hook in which mods change the list.</summary>
internal sealed class LayerRun(double seconds) : TimeRun("layers", [Interface, Modify, LayerTimer.Draw], seconds)
{
	private const int Shown = 25;

	public static readonly MethodInfo Interface = typeof(Main).GetMethod("DrawInterface", BindingFlags.Instance | BindingFlags.NonPublic);

	/// <summary>Has to be kept visible, see <see cref="TimeRun.KeepVisible"/>.</summary>
	public static readonly MethodInfo Modify = typeof(SystemLoader).GetMethod(nameof(SystemLoader.ModifyInterfaceLayers), BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

	private readonly MethodTimer whole = MethodTimer.For(Interface), modify = MethodTimer.For(Modify);
	private TimingCost costOfWhole, costOfModify, costOfLayer;
	private double inside;

	// For every group of overrides that takes its turn, see HookTimer.
	private readonly int[] frames = new int[HookTimer.Groups + 1];
	private readonly long[] calls = new long[HookTimer.Groups + 1];
	private int framesBefore;
	private long callsBefore;

	protected override string PutHooksIn()
	{
		if (HookTimer.IsHooked || LayerTimer.IsHooked || whole.IsHooked || modify.IsHooked)
			return "the hooks of the last time are still in place, because another thread calls these methods. Reload mods first";
		try {
			(costOfWhole, costOfModify, costOfLayer) = (MethodTimer.MeasureCost(around: true), MethodTimer.MeasureCost(), LayerTimer.MeasureCost());
			(inside, _) = HookTimer.MeasureCost();
			HookTimer.Hook(Modify);
			modify.Hook();
			LayerTimer.Hook();
			whole.Hook(around: true);
			return null;
		}
		catch (Exception e) {
			RemoveAll();
			return Explain("the interface", e);
		}
	}

	private void RemoveAll()
	{
		HookTimer.Remove();
		LayerTimer.Remove();
		modify.Unhook();
		whole.Unhook();
	}

	protected override void Start()
	{
		whole.Start();
		modify.Start();
		LayerTimer.Start();
		HookTimer.Start();
	}

	protected override void Stop()
	{
		whole.Stop();
		modify.Stop();
		LayerTimer.Stop();
		HookTimer.Stop();
		LayerTimer.Collect(costOfLayer);
	}

	protected override void WhileCounting(double elapsed)
	{
		LayerTimer.Collect(costOfLayer);
		frames[HookTimer.Mode] += Frames - framesBefore;
		calls[HookTimer.Mode] += modify.Calls - callsBefore;
		(framesBefore, callsBefore) = (Frames, modify.Calls);
		HookTimer.NextUpdate();
	}

	protected override void TakeHooksOut(Action<string> say)
	{
		bool lost = HookTimer.Others + whole.Others + modify.Others > 0;
		RemoveAll();
		if (lost)
			say("another thread called these methods too. That is not in the numbers.");
	}

	protected override void Report(double elapsed, Action<string> say, Action<string> log)
	{
		LayerTime[] layers = LayerTimer.Take();
		long draws = layers.Sum(layer => layer.Calls);
		double all = whole.Milliseconds(costOfWhole) - draws * MethodTimer.ToMs(costOfLayer.Total), ofLayers = MethodTimer.ToMs(layers.Sum(layer => layer.Ticks)), ofModify = modify.Milliseconds(costOfModify);
		long bytes = layers.Sum(layer => layer.Bytes);
		string around = MethodNames.HookedBy(Interface);
		say($"{Describe(elapsed)} Main.DrawInterface: {PerFrame(all, whole.Bytes)}, {Per(whole.Calls, Frames, "0.0")} calls per frame.");
		say($"{draws} draws of {layers.Length} layers: {PerFrame(ofLayers, bytes)}. ModSystem.ModifyInterfaceLayers of all mods: {PerFrame(ofModify, modify.Bytes)}. "
			+ $"The rest, in no layer: {PerFrame(all - ofLayers - ofModify, whole.Bytes - bytes - modify.Bytes)}{(around == "" ? "" : $". That includes the hooks around Main.DrawInterface of {around}")}.");
		if (Frames == 0)
			return;
		for (int i = 0; i < Math.Min(Shown, layers.Length); i++) {
			LayerTime layer = layers[i];
			say($"{i + 1}. {layer.Name} [{layer.Mod}]: {PerFrame(MethodTimer.ToMs(layer.Ticks), layer.Bytes)}, {Per(layer.Calls, Frames, "0.0")} draws per frame, longest {MethodTimer.ToMs(layer.Longest):0.00} ms");
		}
		if (layers.Length > Shown)
			say($"{layers.Length - Shown} more layers together: {PerFrame(MethodTimer.ToMs(layers.Skip(Shown).Sum(layer => layer.Ticks)), layers.Skip(Shown).Sum(layer => layer.Bytes))}");
		var mods = HookTimer.Take(inside, frames, calls).Where(each => each.Type != null).GroupBy(each => each.Type.Assembly.GetName().Name)
			.Select(mod => (Name: mod.Key, Ticks: mod.Sum(each => each.PerUpdate), Classes: string.Join(", ", mod.OrderByDescending(each => each.PerUpdate).Take(3).Select(each => each.Type.Name)))).OrderByDescending(mod => mod.Ticks).ToArray();
		say("ModifyInterfaceLayers by mod, ms per frame: " + string.Join("; ", mods.Take(Shown).Select(mod => $"{mod.Name} {MethodTimer.ToMs(mod.Ticks):0.0000} ({mod.Classes})")));
		say($"Our own share is taken off: {Ns(costOfLayer.Total):0} ns for each layer, {Per(draws * MethodTimer.ToMs(costOfLayer.Total), Frames, "0.0000")} ms per frame in all, and it allocates nothing. Still in there are about {Ns(inside):0} ns for each class in ModifyInterfaceLayers. "
			+ "A layer includes the begin and end of its batch, so also sending it to the graphics card. Hooks of mods inside of a layer of the game count for that layer."
			+ (LayerTimer.Lost > 0 ? $" {LayerTimer.Lost} DRAWS ARE MISSING, there were too many or they came from another thread." : ""));
	}

	private string PerFrame(double ms, double bytes) => $"{Per(ms, Frames, "0.000")} ms and {Per(bytes / 1024, Frames, "0.0")} KB per frame";
}
