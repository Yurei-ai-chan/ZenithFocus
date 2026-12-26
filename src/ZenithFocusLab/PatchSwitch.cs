using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Terraria.ModLoader;

namespace ZenithFocusLab;

/// <summary>Turns one ZenithFocus patch on and off. ZenithFocus is not referenced, so this goes through reflection.</summary>
internal sealed class PatchSwitch
{
	private const BindingFlags Own = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

	private Func<string, bool, bool> setEnabled;
	private Action updateHooks;
	private Func<object> status;
	private Func<long> skipped;
	private bool wasActive;

	public string Id { get; private init; }

	/// <summary>The class with the hooks of the patch.</summary>
	public Type Class { get; private init; }

	public string Status => status()?.ToString() ?? "unknown";

	public bool IsActive => Status == "Active";

	/// <summary>Whether switching it on is enough. "Standby (TurnedOff)" is a patch that was on when the mods were loaded.</summary>
	public bool IsInstalled => IsActive || Status == "Standby (TurnedOff)";

	public long Skipped => skipped();

	/// <summary>The PatchManager of ZenithFocus, or null when that is not loaded.</summary>
	public static object FindGuard() =>
		ModLoader.TryGetMod("ZenithFocus", out Mod zenithFocus) ? zenithFocus.GetType().GetProperty("Guard", Own).GetValue(zenithFocus) : null;

	/// <summary>The methods whose hooks ZenithFocus moves during the game, and the ids of the patches.</summary>
	public static (string, MethodInfo)[] HookedMethods(object guard) =>
		((string, MethodInfo)[])guard.GetType().GetMethod("GetHookedMethods", Own).Invoke(guard, null);

	/// <summary>
	/// The patches that hook this method or depend on what it does. As soon as anybody else edits it, they turn themselves
	/// off until mods are reloaded. Those that are off for good anyway do not count.
	/// </summary>
	/// <param name="hookAround">
	/// Somebody puts a plain hook around the method instead of editing it. That is fine on what a patch hooks itself, but not
	/// on what it depends on or leaves out.
	/// </param>
	public static string[] Watching(object guard, MethodBase method, bool hookAround = false)
	{
		return [.. ((IEnumerable)guard.GetType().GetField("_patches", Own).GetValue(guard)).Cast<object>()
			.Where(patch => patch.GetType().GetField("State", Own).GetValue(patch).ToString() is "Standby" or "Active")
			.Where(patch => Methods(patch, "Dependencies").Concat(Methods(patch, "Redirects", "CalleeMethod")).Concat(hookAround ? [] : Methods(patch, "Hooked")).Contains(method))
			.Select(patch => (string)patch.GetType().GetProperty("Id", Own).GetValue(patch))];

		static IEnumerable<object> Methods(object patch, string list, string which = "TargetMethod") =>
			((IEnumerable)patch.GetType().GetProperty(list, Own).GetValue(patch)).Cast<object>().Select(each => each.GetType().GetProperty(which, Own).GetValue(each));
	}

	/// <summary>All patches and what they are doing.</summary>
	public static string Statuses(object guard) =>
		string.Join(", ", ((IEnumerable)guard.GetType().GetMethod("GetStatuses", Own).Invoke(guard, null)).Cast<object>().Select(status => $"{status.GetType().GetProperty("Id").GetValue(status)} {status}"));

	/// <summary>Returns null when there is no such patch, or none that says how often it skipped something.</summary>
	public static PatchSwitch Find(object guard, string id)
	{
		Type type = guard.GetType().Assembly.GetTypes().FirstOrDefault(type => type.GetField("Id", Own) is { IsLiteral: true } field && field.GetRawConstantValue() as string == id);
		if (type?.GetProperty("Skipped", Own)?.GetMethod is not { IsStatic: true } counter || counter.ReturnType != typeof(long))
			return null;
		MethodInfo getStatus = guard.GetType().GetMethod("GetStatus", Own);
		var found = new PatchSwitch {
			Id = id,
			Class = type,
			setEnabled = guard.GetType().GetMethod("SetEnabled", Own).CreateDelegate<Func<string, bool, bool>>(guard),
			updateHooks = guard.GetType().GetMethod("UpdateHooks", Own).CreateDelegate<Action>(guard),
			status = () => getStatus.Invoke(guard, [id]),
			skipped = counter.CreateDelegate<Func<long>>(),
		};
		found.wasActive = found.IsActive;
		return found;
	}

	/// <summary>
	/// Takes effect at once: off means that the hooks are out, unless they cannot be moved safely now. The original code
	/// runs either way. Never call this from inside a method the patch hooks.
	/// </summary>
	public void Set(bool on)
	{
		setEnabled(Id, on);
		updateHooks();
	}

	public void Restore() => Set(wasActive);

	/// <summary>The small method that decides whether something may be skipped.</summary>
	public MethodInfo Decision(string name) => Class.GetMethod(name, Own | BindingFlags.DeclaredOnly);
}
