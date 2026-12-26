using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using MonoMod.RuntimeDetour;

namespace ZenithFocusLab;

/// <summary>Finds the method somebody typed, written the way the profiler prints it: Type::Method.</summary>
internal static class MethodNames
{
	private const BindingFlags Own = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	/// <summary>
	/// The type can be written without its namespace, or with the end of it. #2 behind the method picks the second one with
	/// that name. Capitals do not matter, because the game turns commands into small letters.
	/// </summary>
	/// <param name="problem">What to tell the user when the result is null.</param>
	public static MethodBase Find(string text, IReadOnlyCollection<Type> types, out string problem)
	{
		problem = null;
		int colons = text.LastIndexOf("::", StringComparison.Ordinal);
		if (colons <= 0 || colons + 2 == text.Length) {
			problem = $"{text}: write it as Type::Method, as the profiler does";
			return null;
		}
		string typeName = text[..colons].Replace('/', '+'), name = text[(colons + 2)..];
		int number = 0;
		if (name.LastIndexOf('#') is > 0 and var mark) {
			if (!int.TryParse(name[(mark + 1)..], out number) || number < 1) {
				problem = $"{text}: only a number can follow #";
				return null;
			}
			name = name[..mark];
		}

		var found = types.Where(type => Same(type.FullName, typeName)).ToArray();
		if (found.Length == 0)
			found = types.Where(type => type.FullName is { } full && full.Length > typeName.Length && full[^(typeName.Length + 1)] is '.' or '+' && full.EndsWith(typeName, StringComparison.OrdinalIgnoreCase)).ToArray();
		if (found.Length != 1) {
			problem = found.Length == 0 ? $"no type {typeName} in the game or a loaded mod" : $"{typeName} can be " + Shorten(found.Select(type => type.FullName), " or ");
			return null;
		}

		// The order in the file, so that the numbers stay the same.
		var methods = Declared(found[0]).Where(method => Same(method.Name, name)).OrderBy(method => method.MetadataToken).ToArray();
		if (methods.Length == 0) {
			Type parent = found[0].BaseType;
			while (parent != null && !Declared(parent).Any(method => Same(method.Name, name)))
				parent = parent.BaseType;
			problem = parent == null ? $"{found[0].FullName} has no method {name}" : $"{found[0].FullName} does not have its own {name}. That code is in {parent.FullName}";
			return null;
		}
		if (number > methods.Length || number == 0 && methods.Length > 1) {
			problem = $"put one of these numbers behind {name}: " + string.Join(", ", methods.Select((method, index) => $"#{index + 1} ({Parameters(method)})"));
			return null;
		}
		MethodBase result = methods[Math.Max(number, 1) - 1];
		problem = WhyNot(result);
		return problem == null ? result : null;
	}

	public static string Describe(MethodBase method) => $"{method.DeclaringType.FullName}::{method.Name}{(IsOverloaded(method) ? $"({Parameters(method)})" : "")}";

	/// <summary>
	/// Whether the JIT may have copied the method into its callers, where no hook can see it. The .NET 8 of the game never
	/// does that with exception handling, and otherwise only with less than 1 KB of IL.
	/// </summary>
	public static bool MayBeInlined(MethodBase method)
	{
		var flags = method.MethodImplementationFlags;
		var body = method.GetMethodBody();
		return !flags.HasFlag(MethodImplAttributes.NoInlining) && body.ExceptionHandlingClauses.Count == 0
			&& (flags.HasFlag(MethodImplAttributes.AggressiveInlining) || body.GetILAsByteArray().Length <= 1024);
	}

	/// <summary>An async method or an iterator: most of its work happens in another method.</summary>
	public static bool OnlyStarts(MethodBase method) => method.IsDefined(typeof(StateMachineAttribute), false);

	/// <summary>The mods that have hooks or edits on it, without us.</summary>
	public static string HookedBy(MethodBase method)
	{
		var info = DetourManager.GetDetourInfo(method);
		using (info.WithLock()) {
			return string.Join(", ", info.Detours.Select(detour => detour.Entry).Concat(info.ILHooks.Select(edit => edit.ManipulatorMethod)).Select(owner => owner?.DeclaringType)
				.Where(owner => owner?.Namespace != typeof(MethodNames).Namespace).Select(owner => owner?.Assembly.GetName().Name ?? "somebody").Distinct());
		}
	}

	private static string WhyNot(MethodBase method)
	{
		string name = Describe(method);
		try {
			_ = (method.GetParameters(), method.GetMethodBody());
		}
		catch (Exception e) when (e is TypeLoadException or IOException) {
			return $"{name} needs a mod that is not there, so it cannot run: {e.Message}";
		}
		if (method.DeclaringType.IsGenericType || method.IsGenericMethod)
			return $"{name} is generic. It exists several times, once per kind of type argument, and a hook would only see one of them";
		if (method.GetMethodBody() == null)
			return $"{name} has no code of its own: it is abstract or not written in C#";
		if (method.CallingConvention.HasFlag(CallingConventions.VarArgs))
			return $"{name} takes any number of arguments, which hooks cannot do";
		if (method.IsStatic && method.IsConstructor)
			return $"{name} runs only once";
		if (MethodTimer.Needs(method))
			return $"{name} is used by the measurement itself";
		return null;
	}

	private static IEnumerable<MethodBase> Declared(Type type) => type.GetMethods(Own).Concat<MethodBase>(type.GetConstructors(Own));

	private static bool IsOverloaded(MethodBase method) => Declared(method.DeclaringType).Count(other => other.Name == method.Name) > 1;

	private static string Parameters(MethodBase method)
	{
		try {
			return string.Join(", ", method.GetParameters().Select(parameter => parameter.ParameterType.Name));
		}
		catch (Exception e) when (e is TypeLoadException or IOException) {
			return "something of a mod that is not there";
		}
	}

	private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

	private static string Shorten(IEnumerable<string> names, string between) => string.Join(between, names.Take(5)) + (names.Count() > 5 ? ", and more" : "");
}
