using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using MonoMod.Utils;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>The edits that skip a part of a method or write numbers into it, on made-up methods.</summary>
static class EditTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    static readonly List<string> Log = [];
    static bool _yes, _active;

    // ---- A question at the start ----

    public static void A_yes_at_the_start_skips_the_whole_method()
    {
        using var guard = Start(Whole());
        Expect(guard, "Active");
        Check.Equal("question 3, long way 3, False", Handle(3), "no");
        _yes = true;
        Check.Equal("question 3, True", Handle(3), "yes");
        guard.SetEnabled("edit", false);
        Check.Equal("question 3, long way 3, False", Handle(3), "off, before the edit is out");
        guard.UpdateHooks();
        Check.Equal("long way 3, False", Handle(3), "off");
        guard.SetEnabled("edit", true);
        guard.UpdateHooks();
        Check.Equal("question 3, True", Handle(3), "on again");
    }

    public static void Hooks_around_the_method_still_run()
    {
        foreach (bool first in new[] { true, false })
        {
            Hook hook = first ? new Hook(Handler.Method, Around) : null;
            using var guard = Start(Whole());
            using (hook ??= new Hook(Handler.Method, Around))
            {
                _yes = true;
                Check.Equal("around, question 3, True", Handle(3), $"first: {first}");
                Expect(guard, "Active");
            }
        }

        static bool Around(Func<Handler, Animal, bool> original, Handler self, Animal animal)
        {
            Log.Add("around");
            return original(self, animal);
        }
    }

    public static void An_edit_of_another_mod_gets_the_original_code()
    {
        using (new ILHook(Handler.Method, Foreign))
        {
            using var early = Start(Whole());
            Check.True(early.GetStatus("edit").ToString().StartsWith("NotInstalled (ForeignIlEdit"), early.GetStatus("edit").ToString());
            Check.Equal("foreign, long way 3, False", Handle(3), "theirs was first");
        }
        using var guard = Start(Whole());
        _yes = true;
        using (new ILHook(Handler.Method, Foreign))
        {
            Check.Equal("foreign, long way 3, False", Handle(3), "ours steps aside at once");
            Check.True(guard.GetStatus("edit").ToString().StartsWith("AutoDisabled (ForeignIlEdit"), guard.GetStatus("edit").ToString());
        }
        guard.UpdateHooks();
        Check.True(guard.GetStatus("edit").ToString().StartsWith("Removed (ForeignIlEdit"), guard.GetStatus("edit").ToString());
        Check.Equal("long way 3, False", Handle(3), "for the rest of the session");

        static void Foreign(ILContext il) => new ILCursor(il).EmitDelegate(() => Log.Add("foreign"));
    }

    /// <summary>An edit somebody has read may stay beside ours, come later and go again.</summary>
    public static void A_reviewed_edit_can_come_and_go()
    {
        var edit = Whole();
        edit.AllowedEdits = [Review.Of(((ILContext.Manipulator)Known).Method)];
        using var guard = Start(edit);
        _yes = true;
        var known = new ILHook(Handler.Method, Known);
        Expect(guard, "Active");
        Check.Equal("known, question 3, True", Handle(3), "beside ours");
        _yes = false;
        Check.Equal("known, question 3, long way 3, False", Handle(3), "both");
        known.Dispose();
        Expect(guard, "Active");
        guard.UpdateHooks();
        Check.Equal("question 3, long way 3, False", Handle(3), "gone again");
        Expect(guard, "Active");

        static void Known(ILContext il) => new ILCursor(il).EmitDelegate(() => Log.Add("known"));
    }

    public static void A_yes_can_also_mean_false_or_nothing()
    {
        using (var guard = Start(new Shortcut(Answers("Count", typeof(bool)), Shortcut.Part.ReturnFalse, 0, About(nameof(AskAll)), All)))
        {
            Expect(guard, "Active");
            Check.Equal("question 5 x 1.5, count 5 x 1.5, True", Counted(), "no");
            _yes = true;
            Check.Equal("question 5 x 1.5, False", Counted(), "yes");
        }
        Check.Equal("count 5 x 1.5, True", Counted(), "gone");
        using (var guard = Start(new Shortcut(Loops("Around"), Shortcut.Part.Return, 1, Question, All)))
        {
            Expect(guard, "Active");
            Check.Equal("question 2, before, turn 0, turn 1, after", Run("Around", 2), "no");
            _yes = true;
            Check.Equal("question 2", Run("Around", 2), "yes");
        }
        using (var guard = Start(new Shortcut(Answers("Fixed", typeof(bool)), Shortcut.Part.ReturnFalse, 1, About(nameof(AskTwo)), All)))
        {
            _yes = true;
            Log.Clear();
            Check.Equal("False, two x 7", Handler.Fixed(1, "x", 7) + ", " + string.Join(", ", Log), "a static method, from the second argument on");
        }

        static string Counted()
        {
            Log.Clear();
            Log.Add(new Handler { Size = 5 }.Count("x", 1.5f).ToString());
            return string.Join(", ", Log);
        }
    }

    public static void A_question_has_to_fit()
    {
        foreach (var (part, argument, question) in new[]
        {
            (Shortcut.Part.ReturnFalse, 1, nameof(AskAll)), (Shortcut.Part.ReturnFalse, 0, nameof(AskTwo)), (Shortcut.Part.ReturnFalse, 2, nameof(AskTwo)),
            (Shortcut.Part.Return, 0, nameof(AskAll)), (Shortcut.Part.ReturnFalse, 0, nameof(AskNothing)),
        })
        {
            Refuse("TargetMissing", new Shortcut(Answers("Count", typeof(bool)), part, argument, About(question), All), $"{part}, {argument}, {question}");
        }
        Refuse("TargetMissing", new Shortcut(Loops("Around"), Shortcut.Part.ReturnFalse, 1, Question, All), "nothing to return");
    }

    /// <summary>A class can have a constructor for itself beside the one for its objects.</summary>
    public static void The_constructor_of_an_object_is_found()
    {
        var constructor = typeof(TwoConstructors).GetConstructor([]);
        Check.Equal(constructor, MethodSpec.Of(constructor).FindCode(), "found");
        Check.True(typeof(TwoConstructors).TypeInitializer != null, "both are there");
    }

    // ---- A question before a loop ----

    public static void A_yes_before_a_loop_skips_only_the_loop()
    {
        using var guard = Start(new Shortcut(Loops("Around"), Shortcut.Part.Loop, 1, Question, All));
        Expect(guard, "Active");
        Check.Equal("before, question 3, turn 0, turn 1, turn 2, after", Run("Around", 3), "no");
        Check.Equal("before, question 0, after", Run("Around", 0), "no turn anyway");
        Check.Equal("question left out", Run("Around", -1), "the question comes where the loop is, not earlier");
        _yes = true;
        Check.Equal("before, question 3, after", Run("Around", 3), "yes");
        guard.SetEnabled("edit", false);
        guard.UpdateHooks();
        Check.Equal("before, turn 0, turn 1, turn 2, after", Run("Around", 3), "off");
    }

    public static void Only_a_single_plain_loop_will_do()
    {
        foreach (string name in new[] { "Two", "UsedLater", "FromOne", "None" })
            Refuse("EditSiteNotUnique", new Shortcut(Loops(name), Shortcut.Part.Loop, 1, Question, All), name);
        Refuse("TargetMissing", new Shortcut(Loops("Around"), Shortcut.Part.Loop, 0, Question, All), "a question about something else");
        Refuse("TargetMissing", new Shortcut(Loops("Around"), Shortcut.Part.Loop, 2, Question, All), "no such argument");
        Refuse("TargetMissing", new Shortcut(Loops("Around"), Shortcut.Part.ReturnTrue, 1, Question, All), "nothing to return");
        Refuse("TargetMissing", new Shortcut(Loops("Around"), Shortcut.Part.Loop, 1, ((Action<Animal>)Say).Method, All), "not a question");
    }

    // ---- Numbers ----

    public static void Lookups_become_numbers_once_loading_has_finished()
    {
        Lookup.Reset();
        using (var copy = new DynamicMethodDefinition(typeof(Lookup).GetMethod("Uses")))
            Check.True(copy.Definition.Body.Instructions.Any(instruction => instruction.OpCode == OpCodes.Dup), "expected the dup shape");
        var edit = Numbers("Uses");
        using var guard = Create(edit, afterLoading: true);
        guard.Install(new InstallOptions(false, true, _ => false));
        Expect(guard, "Standby (StillLoading)");
        Check.Equal(0, Lookup.Asked, "nothing is looked up while mods load");
        const string Before = "text 9, number 1, text 8, text 5, number 2";
        Check.Equal(Before, Lookup.Uses(), "original");
        Lookup.Offset = 100;
        guard.FinishLoading();
        Expect(guard, "Active");
        Check.Equal("text 109, number 101, text 108, text 105, number 102", Lookup.Uses(), "each number in its place, for the text as it was put together");
        Check.Equal(5, edit.Count, "calls");
        Lookup.Asked = 0;
        Log.Clear();
        Lookup.Uses();
        Check.Equal((0, "may use"), (Lookup.Asked, string.Join(", ", Log)), "nothing is looked up any more");
        Check.Equal(0, edit.CountChanged(), "still right");
        Lookup.Offset = 0;
        Check.Equal(5, edit.CountChanged(), "all wrong");
        guard.SetEnabled("edit", false);
        Check.Equal(Before, Lookup.Uses(), "off, before the edit is out");
        guard.UpdateHooks();
        Check.Equal(Before, Lookup.Uses(), "off");
        guard.SetEnabled("edit", true);
        guard.UpdateHooks();
        Check.Equal(0, edit.CountChanged(), "asked again when it goes in again");
    }

    public static void Jumps_stay_in_the_numbers_or_in_the_original()
    {
        Lookup.Reset();
        using var guard = Create(Numbers("Chosen"), afterLoading: true);
        guard.Install(new InstallOptions(false, true, _ => false));
        guard.FinishLoading();
        Expect(guard, "Active");
        foreach (bool on in new[] { true, false })
        {
            guard.SetEnabled("edit", on);
            foreach (bool second in new[] { false, true })
            {
                (Lookup.Second, Lookup.Asked) = (second, 0);
                Check.Equal($"text {(second ? 5 : 1)}, number 1, text 0, text 0, number 0", Lookup.Chosen(), $"on: {on}, second: {second}");
                Check.Equal(on ? 0 : 1, Lookup.Asked, $"asked, on: {on}, second: {second}");
            }
        }
    }

    public static void Lookups_that_are_not_understood_stay()
    {
        foreach (string name in new[] { "TextUsedTwice", "UnknownText", "NoLookup" })
            Refuse("EditSiteNotUnique", Numbers(name), name);
    }

    public static void A_lookup_that_fails_leaves_the_original()
    {
        Lookup.Reset();
        using var guard = Create(Numbers("Uses"), afterLoading: true);
        guard.Install(new InstallOptions(false, true, _ => false));
        Lookup.Fails = true;
        guard.FinishLoading();
        Check.True(guard.GetStatus("edit").ToString().StartsWith("AutoDisabled (CheckFailed"), guard.GetStatus("edit").ToString());
        Lookup.Fails = false;
        Lookup.Asked = 0;
        Lookup.Uses();
        Check.Equal(5, Lookup.Asked, "the original asks");
    }

    // ---- What a skipped part runs ----

    public static void Everything_behind_the_skipped_part_is_found()
    {
        var found = SkippedCode.Reach([Skipped("Start")], [typeof(Cat)]).Select(method => $"{method.DeclaringType.Name}.{method.Name}").ToArray();
        foreach (string name in new[] { "Behind.Start", "Behind.Plain", "Behind.Kind", "Cat.Speak", "Animal.Base", "Cat.get_Legs", "Holder`1.Get", "Behind.Named" })
            Check.True(found.Contains(name), name + " in " + string.Join(", ", found));
        Check.True(found.Any(name => name.Contains("b__")), "the lambda");
        Check.True(found.Any(name => name.EndsWith("MoveNext")), "the loop with yield");
        Check.True(!found.Any(name => name.StartsWith("Enumerable") || name.StartsWith("Dog") || name.StartsWith("String")), "neither .NET nor another animal");
    }

    public static void A_hook_on_any_of_it_turns_the_patch_off_at_once()
    {
        var behind = SkippedCode.Reach([Skipped("Start")], [typeof(Cat)]);
        string known = SkippedCode.Fingerprint(behind);
        int tried = 0;
        foreach (var method in behind.Where(method => !method.IsGenericMethod && !method.DeclaringType.IsGenericType))
        {
            using var guard = Create(Whole(), behind: SkippedCode.Watch([Skipped("Start")], [typeof(Cat)], known));
            guard.Install(new InstallOptions(false, true, _ => false));
            guard.FinishLoading();
            Expect(guard, "Active");
            _yes = true;
            using (new ILHook(method, _ => { }))
            {
                Check.True(guard.GetStatus("edit").ToString().StartsWith("AutoDisabled (ForeignIlEdit"), $"{method}: {guard.GetStatus("edit")}");
                Check.Equal("question 3, long way 3, False", Handle(3), "the original runs, with whatever was hooked");
            }
            tried++;
        }
        Check.True(tried >= 9, $"{tried} methods");
    }

    public static void Changed_or_unreadable_code_behind_it_is_refused()
    {
        Status("Active", SkippedCode.Watch([Skipped("Start")], [typeof(Cat)], SkippedCode.Fingerprint(SkippedCode.Reach([Skipped("Start")], [typeof(Cat)]))));
        Status("NotInstalled (UnknownFingerprint", SkippedCode.Watch([Skipped("Start")], [typeof(Dog)], SkippedCode.Fingerprint(SkippedCode.Reach([Skipped("Start")], [typeof(Cat)]))));
        Status("NotInstalled (TargetMissing", SkippedCode.Watch([Skipped("Start")], [], ""));
        Status("NotInstalled (TargetMissing", SkippedCode.Watch([null], [typeof(Cat)], ""));

        static void Status(string expected, Dependency[] behind)
        {
            using var guard = Create(new Shortcut(new MethodSpec(typeof(Handler), "Handle", false, typeof(bool), typeof(Animal)), Shortcut.Part.ReturnTrue, 1, Question, IlFingerprint.Compute(Handler.Method)), behind: behind);
            guard.Install(new InstallOptions(false, false, _ => false));
            guard.FinishLoading();
            Check.True(guard.GetStatus("edit").ToString().StartsWith(expected), $"{expected}: {guard.GetStatus("edit")}");
        }
    }

    // ---- Helpers ----

    const string All = "";

    static MethodInfo Question => ((Func<Animal, bool>)Ask).Method;

    static bool Ask(Animal animal)
    {
        Log.Add("question " + animal.Number);
        return _active && _yes;
    }

    static void Say(Animal animal) { }

    static MethodInfo About(string name) => typeof(EditTests).GetMethod(name, Any);

    static bool AskAll(Handler handler, string text, float number)
    {
        Log.Add(FormattableString.Invariant($"question {handler.Size} {text} {number}"));
        return _active && _yes;
    }

    static bool AskTwo(string text, int number)
    {
        Log.Add($"two {text} {number}");
        return _active && _yes;
    }

    static bool AskNothing() => _yes;

    static MethodSpec Answers(string name, Type result) => name == "Fixed" ? new(typeof(Handler), name, true, result, typeof(int), typeof(string), typeof(int))
        : new(typeof(Handler), name, false, result, typeof(string), typeof(float));

    static bool MayUse()
    {
        Log.Add("may use");
        return _active;
    }

    static MethodSpec Loops(string name) => new(typeof(Handler), name, false, typeof(void), typeof(Animal));

    static Shortcut Whole() => new(new MethodSpec(typeof(Handler), "Handle", false, typeof(bool), typeof(Animal)), Shortcut.Part.ReturnTrue, 1, Question, All);

    static ConstantAnswers Numbers(string name) => new(new MethodSpec(typeof(Lookup), name, true, typeof(string)),
        [typeof(Lookup).GetMethod("ByText", Any), typeof(Lookup).GetMethod("ByType", Any)], ((Func<bool>)MayUse).Method, All);

    static MethodInfo Skipped(string name) => typeof(Behind).GetMethod(name, Any);

    static PatchManager Create(MethodEdit edit, bool afterLoading = false, Dependency[] behind = null)
    {
        (_yes, _active) = (false, false);
        Log.Clear();
        var guard = new PatchManager(_ => { }, _ => { });
        guard.Register(new Patch("edit", [], active => _active = active) { MoreEdits = [edit], AfterLoading = afterLoading, Dependencies = behind ?? [] });
        guard.ApplySettings(_ => true);
        return guard;
    }

    static PatchManager Start(MethodEdit edit)
    {
        var guard = Create(edit);
        guard.Install(new InstallOptions(false, true, _ => false));
        guard.FinishLoading();
        return guard;
    }

    static void Refuse(string reason, MethodEdit edit, string what)
    {
        using var guard = Start(edit);
        Check.True(guard.GetStatus("edit").ToString().StartsWith($"NotInstalled ({reason}"), $"{what}: {guard.GetStatus("edit")}");
    }

    static void Expect(PatchManager guard, string status) => Check.Equal(status, guard.GetStatus("edit").ToString(), "status");

    static string Handle(int number)
    {
        Log.Clear();
        Log.Add(new Handler().Handle(new Cat { Number = number }).ToString());
        return string.Join(", ", Log);
    }

    static string Run(string name, int number)
    {
        Log.Clear();
        typeof(Handler).GetMethod(name).CreateDelegate<Action<Animal>>(new Handler())(new Cat { Number = number });
        return string.Join(", ", Log);
    }

    sealed class Handler
    {
        public static MethodInfo Method => typeof(Handler).GetMethod(nameof(Handle));

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool Handle(Animal animal)
        {
            Log.Add("long way " + animal.Number);
            return false;
        }

        public int Size;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public bool Count(string text, float number)
        {
            Log.Add(FormattableString.Invariant($"count {Size} {text} {number}"));
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Fixed(int first, string text, int number) => true;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Around(Animal animal)
        {
            if (animal.Number < 0)
            {
                Log.Add("question left out");
                return;
            }
            Log.Add("before");
            for (int i = 0; i < animal.Number; i++)
                Log.Add("turn " + i);
            Log.Add("after");
        }

        public void Two(Animal animal)
        {
            for (int i = 0; i < animal.Number; i++)
                Log.Add("turn " + i);
            for (int i = 0; i < animal.Number; i++)
                Log.Add("turn " + i);
        }

        public void UsedLater(Animal animal)
        {
            int i;
            for (i = 0; i < animal.Number; i++)
                Log.Add("turn");
            Log.Add("turns " + i);
        }

        public void FromOne(Animal animal)
        {
            for (int i = 1; i < animal.Number; i++)
                Log.Add("turn");
        }

        public void None(Animal animal) => Log.Add("nothing " + animal.Number);
    }

    abstract class Animal
    {
        public int Number;

        public abstract void Speak();

        public virtual int Legs => 4;

        public virtual void Base() => Number++;
    }

    sealed class Cat : Animal
    {
        public override void Speak() => Log.Add("meow");

        public override int Legs => 3;
    }

    sealed class Dog : Animal
    {
        public override void Speak() => Log.Add("woof");
    }

    static class Holder<T>
    {
        public static T Get(T value) => value;
    }

    static class Behind
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool Start(Animal animal)
        {
            Plain();
            Kind(animal);
            return Names().Any(name => name == Named(Holder<string>.Get("cat")));
        }

        static void Plain() => Log.Add("plain");

        static void Kind(Animal animal)
        {
            animal.Speak();
            animal.Base();
            Log.Add("legs " + animal.Legs);
        }

        static string Named(string name) => name;

        static IEnumerable<string> Names()
        {
            yield return "dog";
            yield return "cat";
        }
    }

    sealed class TwoConstructors
    {
        static readonly int Start = Log.Count;

        public readonly int Number = Start;
    }

    static class Lookup
    {
        const string Folder = "folder";

        public static int Asked, Offset;
        public static bool Fails, Second;

        public static void Reset() => (Asked, Offset, Fails, Second) = (0, 0, false, false);

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int ByText(string text)
        {
            Asked++;
            return Fails ? throw new KeyNotFoundException() : text.Length + (text.EndsWith(Folder) ? 50 : 0) + Offset;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int ByType<T>() => ByText(typeof(T) == typeof(Cat) ? "1" : "22");

        /// <summary>The compiler leaves the folder on the stack for both lookups, as in Infernum.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Uses()
        {
            string folder = Folder;
            int one = ByText(folder + "/aa"), kind = ByType<Cat>(), two = ByText(folder + "/a");
            int three = ByText("plain"), other = ByType<Dog>();
            return Tell(one, kind, two, three, other);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static string Chosen()
        {
            int number = 1;
            if (Second)
                number = 5;
            return Tell(number, ByType<Cat>(), 0, 0, 0);
        }

        static string Tell(int one, int kind, int two, int three, int other) => $"text {one}, number {kind}, text {two}, text {three}, number {other}";

        static string TextUsedTwice()
        {
            string text = Folder;
            return ByText(text) + text;
        }

        static string UnknownText() => ByText(Environment.NewLine).ToString();

        static string NoLookup() => null;
    }
}
