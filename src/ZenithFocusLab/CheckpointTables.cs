using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ZenithFocusLab;

/// <summary>
/// For big mod packs: recipes, samples of every item, drop tables and so on are millions of objects, far too many to
/// remember, and drawing only reads them. They are found by size, left alone as a whole, and compared before and after.
/// A table that did change is none, and from then on it is remembered like everything else.
/// </summary>
internal sealed partial class Checkpoint
{
	/// <summary>A collection with more objects than this in it and below it is a table.</summary>
	public int LargestCollection { get; init; } = 10_000;

	/// <summary>The same for one that did change, and for everything in the first step of <see cref="FindTables"/>.</summary>
	public int LargestChanging { get; init; } = 200_000;

	/// <summary>With more objects than this there is not even a list of them. Each takes about 40 bytes meanwhile, and 30 later.</summary>
	public int MostFound { get; init; } = 15_000_000;

	private sealed class Table(object root, Type type, (Type Type, object[] Objects)[] groups)
	{
		public readonly (Type Type, object[] Objects)[] Groups = groups;
		public ulong[][] Sums;

		public (object, Type) Key => (root, type);

		public int Count { get; } = groups.Sum(group => group.Objects.Length);

		public string Name => $"{NameOfRoot(root)} ({Checkpoint.Name(type)})";
	}

	private readonly HashSet<object> inTables = new(ReferenceEqualityComparer.Instance);
	private readonly HashSet<(object, Type)> changing = [];
	private List<Table> tables;

	// While looking for tables: every object, and from which one it was reached first. Below zero it is a root.
	private List<object> found;
	private List<int> from;
	private readonly List<object> roots = [];
	private int current, next;

	/// <summary>Where the next objects come from, for the names of tables: a static field, an object, or a text.</summary>
	public object Root
	{
		set {
			if (found == null)
				return;
			roots.Add(value);
			current = ~(roots.Count - 1);
		}
	}

	/// <summary>
	/// The largest tables, and how many objects are in all of them.
	/// </summary>
	public string Tables => tables is not { Count: > 0 } ? "" : $", left out {tables.Sum(table => (long)table.Count):N0} objects in {tables.Count} tables that are only compared: "
		+ string.Join("; ", tables.OrderByDescending(table => table.Count).Take(12).Select(table => $"{table.Name} {table.Count:N0}")) + (tables.Count > 12 ? "; and more" : "");

	/// <summary>Looks at everything once, without remembering it.</summary>
	/// <param name="first">Adds what drawing is known to change. That is not in a table, even when a table refers to it.</param>
	/// <param name="rest">Adds everything else.</param>
	/// <returns>Null, or why that is not possible.</returns>
	public string FindTables(Action first, Action rest)
	{
		Clear();
		tables = null;
		inTables.Clear();
		(found, from, next) = ([], [], 0);
		try {
			first();
			string problem = FollowFound();
			int known = found.Count;
			if (problem == null) {
				rest();
				problem = FollowFound();
			}
			if (problem == null)
				CutTables(known);
			return problem;
		}
		finally {
			(found, from) = (null, null);
			roots.Clear();
			Clear();
			// It was as big as everything together.
			seen.TrimExcess();
		}
	}

	private string FollowFound()
	{
		for (; next < found.Count; next++) {
			if (found.Count >= MostFound)
				return $"there are more than {MostFound:N0} objects";
			current = next;
			Shape shape = ShapeOf(found[next].GetType());
			inCollection = shape.IsCollection;
			shape.Visit?.Invoke(found[next], this);
			inCollection = false;
		}
		return null;
	}

	/// <param name="known">So many objects were found in the first step.</param>
	private void CutTables(int known)
	{
		var size = new int[found.Count];
		var table = new int[found.Count];
		var cuts = new List<int>();
		// Every object comes after the one it was reached from. So this sees the innermost collections first, and what is in
		// one table does not make a table of the collection around it.
		for (int i = size.Length - 1; i >= 0; i--) {
			size[i]++;
			table[i] = -1;
			if (size[i] > LargestCollection && IsWholeCollection(i) && (size[i] > LargestChanging || i >= known && !changing.Contains((RootOf(i), found[i].GetType())))) {
				table[i] = cuts.Count;
				cuts.Add(i);
			}
			else if (from[i] >= 0) {
				size[from[i]] += size[i];
			}
		}
		var groups = cuts.Select(_ => new Dictionary<Type, List<object>>()).ToArray();
		for (int i = 0; i < table.Length; i++) {
			if (table[i] < 0 && from[i] >= 0)
				table[i] = table[from[i]];
			if (table[i] < 0)
				continue;
			inTables.Add(found[i]);
			ref List<object> objects = ref CollectionsMarshal.GetValueRefOrAddDefault(groups[table[i]], found[i].GetType(), out _);
			(objects ??= []).Add(found[i]);
		}
		tables = [.. cuts.Select((cut, i) => new Table(RootOf(cut), found[cut].GetType(), [.. groups[i].Select(group => (group.Key, group.Value.ToArray()))]))];
		foreach (Table each in tables)
			each.Sums = Look(each.Groups);
	}

	/// <summary>Not the array inside of a list: the list would get its length back, and the array would not get its elements.</summary>
	private bool IsWholeCollection(int i) =>
		(found[i] is Array || ShapeOf(found[i].GetType()).IsCollection) && (from[i] < 0 || !ShapeOf(found[from[i]].GetType()).IsCollection);

	private object RootOf(int i)
	{
		while (from[i] >= 0)
			i = from[i];
		return roots[~from[i]];
	}

	private static string NameOfRoot(object root) => root switch {
		string text => text,
		FieldInfo field => $"{field.DeclaringType.FullName}.{field.Name}",
		_ => root.GetType().FullName,
	};

	/// <summary>False when nobody has looked for tables yet, or when one has changed since the last look at them.</summary>
	public bool TablesAreCurrent => tables != null && FindChangedTables() == null;

	/// <summary>
	/// Compares all tables with the last look at them. What changed is remembered from the next <see cref="FindTables"/> on,
	/// unless it is too big for that.
	/// </summary>
	/// <returns>Null, or what changed.</returns>
	public string FindChangedTables()
	{
		var texts = new List<string>();
		foreach (Table table in tables) {
			ulong[][] now = Look(table.Groups);
			for (int i = 0; i < now.Length; i++) {
				int field = now[i].AsSpan().CommonPrefixLength(table.Sums[i]);
				if (field == now[i].Length)
					continue;
				texts.Add($"{table.Name}, at {DigestOf(table.Groups[i].Type).Names[field]}");
				changing.Add(table.Key);
				break;
			}
			table.Sums = now;
		}
		return texts.Count == 0 ? null : string.Join("; ", texts);
	}

	// ---- What is remembered, to compare one draw with another ----

	private (Type Type, object[] Objects)[] watched;

	/// <summary>
	/// A number for every field of every class, over all objects that are remembered, and one for every static field. The same
	/// numbers mean the same state. A new object counts as a change, but nobody looks into it.
	/// </summary>
	public ulong[][] Look()
	{
		watched ??= [.. objects.Select(pair => pair.Original).Concat(arrays.Select(pair => pair.Original)).GroupBy(value => value.GetType()).Select(group => (group.Key, group.ToArray()))];
		var values = new ulong[statics.Count];
		for (int i = 0; i < values.Length; i++) {
			object value = statics[i].Field.GetValue(null);
			if (value == null || !statics[i].Field.FieldType.IsValueType) {
				MixObject(ref values[i], value);
				continue;
			}
			ulong[] parts = Look([(value.GetType(), [value])])[0];
			foreach (ulong part in parts)
				values[i] = Mix(values[i], part);
		}
		return [.. Look(watched), values];
	}

	/// <summary>
	/// What came out otherwise in the third look only, and what is not the same in the others either, so that nobody can tell.
	/// </summary>
	public (string[] Only, string[] Restless) Compare(ulong[][] first, ulong[][] second, ulong[][] with, ulong[][] last)
	{
		List<string> only = [], restless = [];
		for (int i = 0; i < first.Length; i++) {
			for (int k = 0; k < first[i].Length; k++) {
				if (first[i][k] != second[i][k] || first[i][k] != last[i][k])
					restless.Add(NameOf(i, k));
				else if (first[i][k] != with[i][k])
					only.Add(NameOf(i, k));
			}
		}
		return ([.. only], [.. restless]);

		string NameOf(int i, int k) => i < watched.Length ? DigestOf(watched[i].Type).Names[k] : $"{Name(statics[k].Field.DeclaringType)}.{statics[k].Field.Name}";
	}

	// ---- The numbers ----

	private delegate void ElementDigest<T>(ref T element, ulong[] sums);

	private readonly Dictionary<Type, (Action<object, ulong[]> Add, string[] Names)> digests = [];

	private ulong[][] Look((Type Type, object[] Objects)[] groups)
	{
		var sums = new ulong[groups.Length][];
		for (int i = 0; i < groups.Length; i++) {
			var (add, names) = DigestOf(groups[i].Type);
			sums[i] = new ulong[names.Length];
			foreach (object each in groups[i].Objects)
				add(each, sums[i]);
		}
		return sums;
	}

	private (Action<object, ulong[]> Add, string[] Names) DigestOf(Type type)
	{
		if (!digests.TryGetValue(type, out var digest))
			digests[type] = digest = MakeDigest(type);
		return digest;
	}

	private (Action<object, ulong[]>, string[]) MakeDigest(Type type)
	{
		if (type.IsArray) {
			Type element = type.GetElementType();
			if (!element.IsValueType)
				return (MixObjects, [Name(type)]);
			if (!ContainsReferences(element))
				return (Generic(nameof(MixElements), element).CreateDelegate<Action<object, ulong[]>>(), [Name(type)]);
			// Such an array with more than one dimension is not followed either.
			if (!type.IsSZArray)
				return ((_, _) => { }, []);
			var ofElement = new DynamicMethod("DigestElement", typeof(void), [element.MakeByRefType(), typeof(ulong[])], typeof(Checkpoint).Module, skipVisibility: true);
			ILGenerator each = ofElement.GetILGenerator();
			MixFields(each, FieldsOf(element, Fields), [], () => each.Emit(OpCodes.Ldarg_0), _ => 0);
			each.Emit(OpCodes.Ret);
			return (Generic(nameof(MixStructs), element).CreateDelegate<Action<object, ulong[]>>(ofElement.CreateDelegate(typeof(ElementDigest<>).MakeGenericType(element))), [Name(type)]);
		}
		var method = new DynamicMethod("Digest", typeof(void), [typeof(object), typeof(ulong[])], typeof(Checkpoint).Module, skipVisibility: true);
		ILGenerator il = method.GetILGenerator();
		if (type.IsPrimitive || type.IsEnum) {
			LoadSum(il, 0);
			il.Emit(OpCodes.Ldarg_0);
			il.Emit(OpCodes.Unbox, type);
			il.Emit(OpCodes.Call, Generic(nameof(MixValue), type));
			il.Emit(OpCodes.Ret);
			return (method.CreateDelegate<Action<object, ulong[]>>(), [Name(type)]);
		}
		FieldInfo[] fields = AllFields(type);
		MixFields(il, fields, [], () => {
			il.Emit(OpCodes.Ldarg_0);
			il.Emit(type.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, type);
		}, i => i);
		il.Emit(OpCodes.Ret);
		return (method.CreateDelegate<Action<object, ulong[]>>(), [.. fields.Select(field => $"{Name(type)}.{field.Name}")]);
	}

	/// <param name="sumOf">In which sum the field with this place belongs.</param>
	private void MixFields(ILGenerator il, FieldInfo[] fields, FieldInfo[] path, Action loadStart, Func<int, int> sumOf)
	{
		for (int i = 0; i < fields.Length; i++) {
			FieldInfo field = fields[i];
			int sum = sumOf(i);
			if (field.FieldType.IsValueType && ContainsReferences(field.FieldType)) {
				MixFields(il, FieldsOf(field.FieldType, Fields), [.. path, field], loadStart, _ => sum);
				continue;
			}
			LoadSum(il, sum);
			loadStart();
			foreach (FieldInfo step in path)
				il.Emit(OpCodes.Ldflda, step);
			il.Emit(field.FieldType.IsValueType ? OpCodes.Ldflda : OpCodes.Ldfld, field);
			il.Emit(OpCodes.Call, field.FieldType.IsValueType ? Generic(nameof(MixValue), field.FieldType) : typeof(Checkpoint).GetMethod(nameof(MixObject), BindingFlags.Static | BindingFlags.NonPublic));
		}
	}

	private static void LoadSum(ILGenerator il, int sum)
	{
		il.Emit(OpCodes.Ldarg_1);
		il.Emit(OpCodes.Ldc_I4, sum);
		il.Emit(OpCodes.Ldelema, typeof(ulong));
	}

	private static MethodInfo Generic(string name, Type type) => typeof(Checkpoint).GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(type);

	private static bool ContainsReferences(Type type) => (bool)typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences)).MakeGenericMethod(type).Invoke(null, null);

	private static ulong Mix(ulong sum, ulong value)
	{
		sum = (sum ^ value) * 0x9E3779B97F4A7C15;
		return sum ^ sum >> 32;
	}

	/// <summary>Which object it is. What is in there counts where that object itself is looked at.</summary>
	private static void MixObject(ref ulong sum, object value) => sum = Mix(sum, (uint)RuntimeHelpers.GetHashCode(value));

	private static void MixObjects(object array, ulong[] sums)
	{
		foreach (object element in (Array)array)
			MixObject(ref sums[0], element);
	}

	private static void MixValue<T>(ref ulong sum, ref T value) => MixBytes(ref sum, ref Unsafe.As<T, byte>(ref value), Unsafe.SizeOf<T>());

	private static void MixElements<T>(object array, ulong[] sums) =>
		MixBytes(ref sums[0], ref MemoryMarshal.GetArrayDataReference((Array)array), (nint)((Array)array).LongLength * Unsafe.SizeOf<T>());

	private static void MixStructs<T>(ElementDigest<T> add, object array, ulong[] sums)
	{
		foreach (ref T element in ((T[])array).AsSpan())
			add(ref element, sums);
	}

	private static void MixBytes(ref ulong sum, ref byte start, nint length)
	{
		ulong now = sum;
		nint at = 0;
		for (; at + 8 <= length; at += 8)
			now = Mix(now, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref start, at)));
		ulong last = 0;
		for (int shift = 0; at < length; at++, shift += 8)
			last |= (ulong)Unsafe.Add(ref start, at) << shift;
		sum = Mix(now, last);
	}
}
