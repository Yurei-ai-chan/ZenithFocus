using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using Microsoft.Xna.Framework;
using MonoMod.Core.Platforms;
using ZenithFocus;
using Terraria;

namespace ZenithFocusLab;

/// <summary>
/// One /stlab time, types, walk or hooks: puts the hooks in, counts for some seconds, and takes them out again. All of it happens
/// at the same place in an update, so a method that is not running there when the hooks go in is not running when they go
/// out either.
/// </summary>
/// <param name="name">In front of every line, so that the result can be found in the log.</param>
/// <param name="methods">Everything that gets a hook.</param>
internal abstract class TimeRun(string name, MethodBase[] methods, double seconds)
{
	/// <summary>Putting hooks in stops the game for a moment. It catches up before anything counts.</summary>
	private const double SettleSeconds = 0.5;

	private static readonly HashSet<MethodBase> s_visible = [];

	private long since;
	private bool begun, counting, over;
	private volatile bool canceled;
	private Exception thrown;

	/// <summary>For how long it counts.</summary>
	protected double Seconds => seconds;

	protected int Updates { get; private set; }

	protected int Frames { get; private set; }

	/// <summary>Returns what is wrong when that is not possible. Then no hook may stay.</summary>
	protected abstract string PutHooksIn();

	/// <summary>For <see cref="PutHooksIn"/>. The log gets all of it, because the place in the code says more than the message.</summary>
	protected string Explain(string what, Exception e)
	{
		thrown = e;
		return $"cannot measure {what}, {e.GetType().Name}: {e.Message}";
	}

	protected abstract void Start();

	protected abstract void Stop();

	/// <summary>In every update while it counts, at the same place where the hooks went in.</summary>
	protected virtual void WhileCounting(double elapsed)
	{
	}

	/// <param name="say">For the chat and the log.</param>
	/// <param name="log">For the log alone.</param>
	protected abstract void Report(double elapsed, Action<string> say, Action<string> log);

	/// <summary>Leaves those in place that cannot go, and says so.</summary>
	protected abstract void TakeHooksOut(Action<string> say);

	/// <summary>From any thread, when the world goes away. The rest happens in the next <see cref="Update"/>.</summary>
	public void Cancel() => canceled = true;

	/// <summary>After an update of the world.</summary>
	public virtual void CountUpdate() => Updates++;

	private void CountFrame(GameTime time) => Frames++;

	/// <summary>Once per update, on the main thread. Returns false when it is done and the hooks are out.</summary>
	public bool Update(Action<string> say, Action<string> log)
	{
		if (!begun && !TryBegin(Say, line => log($"{name}: {line}")))
			return false;
		double elapsed = Stopwatch.GetElapsedTime(since).TotalSeconds;
		if (!over && !counting && elapsed >= SettleSeconds) {
			counting = true;
			(Updates, Frames, elapsed, since) = (0, 0, 0, Stopwatch.GetTimestamp());
			Start();
		}
		if (!over && !canceled && counting && HookMoment.IsSafe)
			WhileCounting(elapsed);
		if (!over && (canceled || counting && elapsed >= seconds)) {
			Abort();
			Stop();
			if (counting)
				Report(elapsed, Say, line => log($"{name}: {line}"));
			else
				Say("nothing was measured, the world went away");
		}
		// After leaving a world this waits for the title screen.
		if (!over || !HookMoment.IsSafe)
			return true;
		TakeHooksOut(Say);
		return false;

		void Say(string line) => say($"{name}: {line}");
	}

	/// <summary>When mods are unloaded, instead of the next <see cref="Update"/>. The hooks have to go separately.</summary>
	public void Abort()
	{
		over = true;
		Main.OnPostDraw -= CountFrame;
	}

	private bool TryBegin(Action<string> say, Action<string> log)
	{
		if (canceled || !HookMoment.IsSafe) {
			say("not now, another thread is changing the world");
			return false;
		}
		if (Array.Find(methods, IsRunning) is { } running) {
			say($"{MethodNames.Describe(running)} is running right now, because this command runs inside of it. Its hook could never be taken out safely");
			return false;
		}
		if (PutHooksIn() is { } problem) {
			say(problem);
			if (thrown != null)
				log(thrown.ToString());
			return false;
		}
		begun = true;
		Main.OnPostDraw += CountFrame;
		since = Stopwatch.GetTimestamp();
		return true;
	}

	/// <summary>
	/// While mods load, before anything is compiled that calls these: a caller with a copy of one of them would never come
	/// through a hook that goes in later.
	/// </summary>
	internal static void KeepVisible(IEnumerable<MethodBase> methods)
	{
		foreach (var method in methods) {
			PlatformTriple.Current.TryDisableInlining(method);
			s_visible.Add(method);
		}
	}

	/// <summary>Whether hooks on it are sure to see every call.</summary>
	internal static bool IsKeptVisible(MethodBase method) => s_visible.Contains(method);

	/// <summary>Methods with hooks run as copies, whose names contain the one of the original.</summary>
	internal static bool IsRunning(MethodBase method)
	{
		string wanted = Normal($"{method.DeclaringType.FullName}::{method.Name}(");
		return new StackTrace().GetFrames().Select(frame => frame.GetMethod()).Any(frame => frame == method || frame != null && Normal(frame.Name).Contains(wanted));

		static string Normal(string text) => text.Replace("::", ":").Replace('/', '+');
	}

	/// <summary>What the world did meanwhile.</summary>
	protected string Describe(double elapsed) =>
		$"{Updates} updates and {Frames} frames in {elapsed:0.0} s{(Updates == 0 ? ". THE WORLD DID NOT UPDATE: paused, or another window is in front" : "")}.";

	protected static double Ns(double ticks) => MethodTimer.ToMs(ticks) * 1e6;

	protected static string Per(double value, int count, string format) => count == 0 ? "?" : (value / count).ToString(format);
}
