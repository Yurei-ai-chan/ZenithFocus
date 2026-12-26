using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;

namespace ZenithFocusLab;

/// <summary>
/// Remembers the fields of many objects and puts them back, so that the same frame can be drawn again from the same state.
/// Starts at the given static fields and objects and follows every reference to a type the caller allows.
/// What it cannot put back: anything on the graphics card, unmanaged memory, and what other threads do meanwhile.
/// </summary>
/// <remarks>
/// All or nothing. A list that gets its length back but not its elements is one the game could never have made, and whoever
/// uses it next brings the game down. So what belongs together is remembered together or left alone together.
/// </remarks>
/// <param name="follows">Whether the fields that a class or struct declares belong to the state.</param>
/// <param name="leaves">Fields of such a type keep whatever they hold then. For things that live on the graphics card.</param>
internal sealed partial class Checkpoint(Func<Type, bool> follows, Func<Type, bool> leaves)
{
	/// <summary>Big enough for every list the game draws from, too small for its world, map and recipes.</summary>
	public const int LongestArray = 2_000_000;

	private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

	private delegate void ElementVisitor<T>(ref T element, Checkpoint checkpoint);

	private sealed class Shape
	{
		public bool Follow;
		public Action<object, Checkpoint> Visit;
		public Action<object, object> Copy;
		public bool IsCollection;

		/// <summary>How often a collection was changed. Null when it does not count that.</summary>
		public Func<object, int> Version;
	}

	private static readonly Func<object, object> Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Func<object, object>>();
	private static readonly MethodInfo Push = typeof(Checkpoint).GetMethod(nameof(Add), BindingFlags.Instance | BindingFlags.NonPublic);

	// Kept between checkpoints: making them takes much longer than using them.
	private readonly Dictionary<Type, Shape> shapes = [];
	private readonly Dictionary<Type, bool> holdsReferences = [], holdsPointers = [];

	private readonly HashSet<FieldInfo> counted = [];
	private readonly Dictionary<string, (int Fields, SortedSet<string> Missing)> unloadable = [];

	private readonly HashSet<object> seen = new(ReferenceEqualityComparer.Instance);
	private readonly Queue<object> open = new();
	private readonly List<(object Original, object Copy, Shape Shape)> objects = [];
	private readonly List<(Array Original, Array Copy)> arrays = [];
	private readonly List<(FieldInfo Field, object Value)> statics = [];

	private bool taken, inCollection;

	/// <summary>
	/// With more objects than this, or more memory for the copies, nothing is remembered. An object takes 300 to 600 bytes with
	/// everything around it, and a computer with 16 GB has about 2 GB left while the game runs.
	/// </summary>
	public int Limit { get; init; } = 1_000_000;

	public long MostBytes { get; init; } = 500_000_000;

	public int Objects => objects.Count + arrays.Count;

	public long Bytes { get; private set; }

	/// <summary>
	/// Classes and fields that could not be read, because a static constructor failed or a mod they refer to is not loaded.
	/// </summary>
	public int Unreadable { get; private set; }

	public void Clear()
	{
		seen.Clear();
		open.Clear();
		objects.Clear();
		arrays.Clear();
		statics.Clear();
		watched = null;
		Bytes = 0;
		taken = false;
	}

	/// <summary>
	/// Fields whose type is in a mod that is not installed. They are left out: nobody can put anything into them. The names of
	/// what is missing belong to the mod that has the fields.
	/// </summary>
	public IReadOnlyDictionary<string, (int Fields, SortedSet<string> Missing)> Unloadable => unloadable;

	/// <summary>
	/// The static fields worth remembering. Reading one runs the static constructor of its class. Some, like Main.rand, have a
	/// value for each thread, and this only sees its own.
	/// </summary>
	public FieldInfo[] StaticFields(IEnumerable<Type> types) => types
		.Where(type => !type.ContainsGenericParameters && !type.IsEnum)
		.SelectMany(type => FieldsOf(type, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
		.Where(field => !field.IsLiteral && !(field.IsInitOnly && field.FieldType.IsValueType) && !field.FieldType.IsPointer && !field.FieldType.IsFunctionPointer && !field.FieldType.IsByRefLike)
		.ToArray();

	private FieldInfo[] FieldsOf(Type type, BindingFlags which) => Array.FindAll(type.GetFields(which), IsLoadable);

	/// <summary>The type of a field is only looked for when somebody asks for it.</summary>
	private bool IsLoadable(FieldInfo field)
	{
		try {
			return field.FieldType != null;
		}
		catch (Exception e) when (IsMissing(e)) {
			// The same field is asked for several times.
			if (counted.Add(field)) {
				string mod = field.DeclaringType.Assembly.GetName().Name;
				var (fields, missing) = unloadable.GetValueOrDefault(mod, (0, []));
				missing.Add(((e as FileNotFoundException)?.FileName ?? (e as FileLoadException)?.FileName)?.Split(',')[0] ?? (e as TypeLoadException)?.TypeName ?? e.GetType().Name);
				unloadable[mod] = (fields + 1, missing);
			}
			return false;
		}
	}

	/// <summary>Not found, found in another version, or found without the type.</summary>
	private static bool IsMissing(Exception e) => e is TypeLoadException or FileNotFoundException or FileLoadException;

	/// <summary>Sets fields that are of no use to null, so that the same array is quicker the next time.</summary>
	public void AddStatics(FieldInfo[] fields)
	{
		for (int i = 0; i < fields.Length; i++) {
			if (fields[i] is not { } field)
				continue;
			if (!field.FieldType.IsValueType && Leaves(field.FieldType)) {
				fields[i] = null;
				continue;
			}
			object value;
			try {
				value = field.GetValue(null);
			}
			catch (Exception) {
				fields[i] = null;
				Unreadable++;
				continue;
			}
			// The runtime does not let anyone write these, but what they refer to still changes.
			if (!field.IsInitOnly && !HoldsPointers(field.FieldType))
				statics.Add((field, value));
			if (value != null && !field.FieldType.IsPrimitive) {
				Root = field;
				Add(value);
			}
		}
	}

	/// <summary>Call this first. The object stays as it is, and so does everything that only it refers to.</summary>
	public void LeaveOut(object value) => seen.Add(value);

	/// <summary>Follows everything that was added, and is ready to put it back.</summary>
	/// <returns>Null, or why nothing is remembered.</returns>
	public string Take()
	{
		string problem = Follow() ?? FindChange();
		if (problem != null)
			Clear();
		taken = problem == null;
		return problem;
	}

	private string Follow()
	{
		long start = GC.GetAllocatedBytesForCurrentThread() - Bytes;
		while (open.TryDequeue(out object next)) {
			if (Objects >= Limit || Bytes >= MostBytes)
				return $"too much to remember. {Objects} objects need {Bytes / 1_000_000} MB, and there are more. Most of them are {MostCommon()}";
			if (next is Array array) {
				arrays.Add((array, (Array)array.Clone()));
				ShapeOf(array.GetType()).Visit?.Invoke(array, this);
			}
			else {
				Shape shape = ShapeOf(next.GetType());
				object copy = Clone(next);
				// The copy must not close or free anything the original still uses.
				GC.SuppressFinalize(copy);
				objects.Add((next, copy, shape));
				inCollection = shape.IsCollection;
				shape.Visit?.Invoke(next, this);
				inCollection = false;
			}
			Bytes = GC.GetAllocatedBytesForCurrentThread() - start;
		}
		return null;
	}

	/// <summary>A collection that another thread changes meanwhile may have been copied in the middle of it.</summary>
	private string FindChange()
	{
		foreach ((object original, object copy, Shape shape) in objects) {
			if (shape.Version != null && shape.Version(original) != shape.Version(copy))
				return $"another thread is changing a {Name(original.GetType())}";
		}
		return null;
	}

	private string MostCommon() => string.Join(", ", objects.Select(pair => pair.Original).Concat(arrays.Select(pair => pair.Original))
		.GroupBy(value => value.GetType()).OrderByDescending(group => group.Count()).Take(8).Select(group => $"{group.Count()} {Name(group.Key)}"));

	private static string Name(Type type) => type.IsGenericType ? $"{type.Name}[{string.Join(", ", type.GetGenericArguments().Select(Name))}]" : type.Name;

	public void Restore()
	{
		if (!taken)
			throw new InvalidOperationException("nothing is remembered");
		foreach ((object original, object copy, Shape shape) in objects)
			shape.Copy(copy, original);
		foreach ((Array original, Array copy) in arrays)
			Array.Copy(copy, original, copy.Length);
		foreach ((FieldInfo field, object value) in statics)
			field.SetValue(null, value);
	}

	/// <summary>Also called by the code made in here.</summary>
	internal void Add(object value)
	{
		if (value == null || !ShapeOf(value.GetType()).Follow)
			return;
		// A collection needs its array, however long that is.
		if (value is Array array && (array.Length == 0 || (array.Length > LongestArray && !inCollection)))
			return;
		if (inTables.Contains(value) || !seen.Add(value))
			return;
		if (found == null) {
			open.Enqueue(value);
			return;
		}
		found.Add(value);
		from.Add(current);
	}

	private bool Leaves(Type type) => type.IsArray ? Leaves(type.GetElementType()) : type.IsPointer || leaves(type);

	private bool Follows(Type type)
	{
		if (type.IsArray)
			return !Leaves(type) && !HoldsPointers(type);
		return type.Assembly == typeof(object).Assembly || type.Assembly == typeof(Stack<>).Assembly ? IsCollection(type) : follows(type);
	}

	/// <summary>These are only as interesting as what they hold, but they always change.</summary>
	private static bool IsCollection(Type type) =>
		type.Namespace == "System.Collections.Generic" && !typeof(IEqualityComparer).IsAssignableFrom(type) && !typeof(IComparer).IsAssignableFrom(type);

	private Shape ShapeOf(Type type)
	{
		if (shapes.TryGetValue(type, out Shape shape))
			return shape;
		try {
			shape = MakeShape(type);
		}
		catch (Exception e) when (IsMissing(e)) {
			Unreadable++;
			shape = new Shape();
		}
		shapes.Add(type, shape);
		return shape;
	}

	private Shape MakeShape(Type type)
	{
		var shape = new Shape();
		if (typeof(Delegate).IsAssignableFrom(type) || type == typeof(string) || type.IsPrimitive || type.IsEnum || Leaves(type) || (!type.IsValueType && !Follows(type)))
			return shape;
		if (type.IsArray) {
			shape.Follow = true;
			Type element = type.GetElementType();
			if (!element.IsValueType)
				shape.Visit = VisitObjects;
			else if (HoldsReferences(element) && type.IsSZArray)
				shape.Visit = MakeArrayVisitor(element);
			return shape;
		}

		FieldInfo[] fields = AllFields(type);
		// Memory that was asked for by hand may have been given back since, and then only the object knows what is true.
		if (fields.Any(field => HoldsPointers(field.FieldType)))
			return shape;
		FieldInfo[] ofCollection = fields.Where(field => IsCollection(field.DeclaringType)).ToArray();
		if (ofCollection.Length > 0) {
			// The length without the array would be of no use. This happens with things that live on the graphics card.
			if (ofCollection.Any(field => field.FieldType.IsArray && !ShapeOf(field.FieldType).Follow))
				return shape;
			shape.IsCollection = true;
			if (ofCollection.FirstOrDefault(field => field.Name is "_version" or "version" && field.FieldType == typeof(int)) is { } version)
				shape.Version = MakeGetter(version);
		}
		shape.Follow = true;
		shape.Copy = type.IsValueType ? MakeBoxCopy(type) : MakeCopy(type, fields.Where(field => field.FieldType.IsValueType || !Leaves(field.FieldType)));
		if (fields.Any(field => HoldsReferences(field.FieldType)))
			shape.Visit = MakeVisitor(type, fields);
		return shape;
	}

	/// <summary>Also those of its base classes, except where a class does not belong to the state.</summary>
	private FieldInfo[] AllFields(Type type)
	{
		var levels = new List<Type>();
		for (Type level = type; level != null && level != typeof(object) && level != typeof(ValueType); level = level.BaseType) {
			if (type.IsValueType || Follows(level))
				levels.Add(level);
		}
		return levels.SelectMany(level => FieldsOf(level, Fields)).ToArray();
	}

	private static void VisitObjects(object array, Checkpoint checkpoint)
	{
		foreach (object element in (Array)array)
			checkpoint.Add(element);
	}

	/// <summary>Whether a field of this type can lead to an object that is followed.</summary>
	private bool HoldsReferences(Type type)
	{
		if (type.IsPrimitive || type.IsEnum || type.IsPointer || type.IsFunctionPointer || type.IsByRefLike)
			return false;
		if (!type.IsValueType)
			return !Leaves(type) && type != typeof(string) && !typeof(Delegate).IsAssignableFrom(type);
		if (holdsReferences.TryGetValue(type, out bool known))
			return known;
		return holdsReferences[type] = FieldsOf(type, Fields).Any(field => HoldsReferences(field.FieldType));
	}

	private bool HoldsPointers(Type type)
	{
		if (type.IsArray)
			return HoldsPointers(type.GetElementType());
		if (type.IsPointer || type.IsFunctionPointer || type == typeof(IntPtr) || type == typeof(UIntPtr))
			return true;
		if (!type.IsValueType || type.IsPrimitive || type.IsEnum)
			return false;
		if (holdsPointers.TryGetValue(type, out bool known))
			return known;
		return holdsPointers[type] = FieldsOf(type, Fields).Any(field => HoldsPointers(field.FieldType));
	}

	// ---- Generated code: reflection would take seconds for this many fields ----

	private static Action<object, object> MakeCopy(Type type, IEnumerable<FieldInfo> fields)
	{
		var method = new DynamicMethod("Copy", typeof(void), [typeof(object), typeof(object)], typeof(Checkpoint).Module, skipVisibility: true);
		ILGenerator il = method.GetILGenerator();
		foreach (FieldInfo field in fields) {
			il.Emit(OpCodes.Ldarg_1);
			il.Emit(OpCodes.Castclass, type);
			il.Emit(OpCodes.Ldarg_0);
			il.Emit(OpCodes.Castclass, type);
			il.Emit(OpCodes.Ldfld, field);
			il.Emit(OpCodes.Stfld, field);
		}
		il.Emit(OpCodes.Ret);
		return method.CreateDelegate<Action<object, object>>();
	}

	/// <summary>Of a struct in a box. An enumerator there moves on, although nobody can get at its fields.</summary>
	private static Action<object, object> MakeBoxCopy(Type type)
	{
		var method = new DynamicMethod("CopyBox", typeof(void), [typeof(object), typeof(object)], typeof(Checkpoint).Module, skipVisibility: true);
		ILGenerator il = method.GetILGenerator();
		il.Emit(OpCodes.Ldarg_1);
		il.Emit(OpCodes.Unbox, type);
		il.Emit(OpCodes.Ldarg_0);
		il.Emit(OpCodes.Unbox, type);
		il.Emit(OpCodes.Cpobj, type);
		il.Emit(OpCodes.Ret);
		return method.CreateDelegate<Action<object, object>>();
	}

	private static Func<object, int> MakeGetter(FieldInfo field)
	{
		var method = new DynamicMethod("Get", typeof(int), [typeof(object)], typeof(Checkpoint).Module, skipVisibility: true);
		ILGenerator il = method.GetILGenerator();
		il.Emit(OpCodes.Ldarg_0);
		il.Emit(OpCodes.Castclass, field.DeclaringType);
		il.Emit(OpCodes.Ldfld, field);
		il.Emit(OpCodes.Ret);
		return method.CreateDelegate<Func<object, int>>();
	}

	private Action<object, Checkpoint> MakeVisitor(Type type, FieldInfo[] fields)
	{
		var method = new DynamicMethod("Visit", typeof(void), [typeof(object), typeof(Checkpoint)], typeof(Checkpoint).Module, skipVisibility: true);
		ILGenerator il = method.GetILGenerator();
		VisitFields(il, fields, [], () => {
			il.Emit(OpCodes.Ldarg_0);
			il.Emit(type.IsValueType ? OpCodes.Unbox : OpCodes.Castclass, type);
		});
		il.Emit(OpCodes.Ret);
		return method.CreateDelegate<Action<object, Checkpoint>>();
	}

	private Action<object, Checkpoint> MakeArrayVisitor(Type element)
	{
		var method = new DynamicMethod("VisitElement", typeof(void), [element.MakeByRefType(), typeof(Checkpoint)], typeof(Checkpoint).Module, skipVisibility: true);
		ILGenerator il = method.GetILGenerator();
		VisitFields(il, FieldsOf(element, Fields), [], () => il.Emit(OpCodes.Ldarg_0));
		il.Emit(OpCodes.Ret);
		Delegate visit = method.CreateDelegate(typeof(ElementVisitor<>).MakeGenericType(element));
		return typeof(Checkpoint).GetMethod(nameof(VisitElements), BindingFlags.Static | BindingFlags.NonPublic).MakeGenericMethod(element)
			.CreateDelegate<Action<object, Checkpoint>>(visit);
	}

	private static void VisitElements<T>(ElementVisitor<T> visit, object array, Checkpoint checkpoint)
	{
		foreach (ref T element in ((T[])array).AsSpan())
			visit(ref element, checkpoint);
	}

	private void VisitFields(ILGenerator il, FieldInfo[] fields, FieldInfo[] path, Action loadStart)
	{
		foreach (FieldInfo field in fields.Where(field => HoldsReferences(field.FieldType))) {
			if (field.FieldType.IsValueType) {
				VisitFields(il, FieldsOf(field.FieldType, Fields), [.. path, field], loadStart);
				continue;
			}
			il.Emit(OpCodes.Ldarg_1);
			loadStart();
			foreach (FieldInfo step in path)
				il.Emit(OpCodes.Ldflda, step);
			il.Emit(OpCodes.Ldfld, field);
			il.Emit(OpCodes.Call, Push);
		}
	}
}
