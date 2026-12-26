using System;
using System.Diagnostics;
using System.Linq;

namespace GuardTests;

static class Program
{
    static int _failed;

    static int Main(string[] args)
    {
        var suites = new[] { typeof(RuleTests), typeof(ReadOnlyTests), typeof(ReviewTests), typeof(TextTests), typeof(HookTests), typeof(WrapTests), typeof(EditTests), typeof(GroupTests), typeof(SwitchTests), typeof(ThreadTests), typeof(UnloadTests) }.ToList();
        if (args.Length > 0)
        {
            RealTargetTests.UseGameFolder(args[0]);
            InstalledMods.UseGameFolder(args[0]);
            if (args is [_, "review"])
            {
                Review.Print();
                return 0;
            }
            suites.AddRange([typeof(RealTargetTests), typeof(HitFilterTests), typeof(RealDamageTests), typeof(HitJumpTests), typeof(RealHitTests), typeof(AskedJumpTests), typeof(OptInTests), typeof(HookMomentTests), typeof(InstalledModTests)]);
        }
        else
        {
            Console.WriteLine("SKIPPED RealTargetTests, HitFilterTests, RealDamageTests, HitJumpTests, RealHitTests, AskedJumpTests, OptInTests, HookMomentTests and InstalledModTests: pass the tModLoader folder as the first argument.");
        }

        int count = 0;
        foreach (var suite in suites)
        {
            foreach (var test in suite.GetMethods().Where(method => method.IsStatic && method.GetParameters().Length == 0))
            {
                count++;
                Run($"{suite.Name}.{test.Name}", test.CreateDelegate<Action>());
            }
        }
        Console.WriteLine($"{count - _failed}/{count} passed");
        return _failed == 0 ? 0 : 1;
    }

    static void Run(string name, Action test)
    {
        try
        {
            test();
            Console.WriteLine("ok    " + name);
        }
        catch (Exception e)
        {
            _failed++;
            Console.WriteLine($"FAIL  {name}: {e.GetType().Name}: {e.Message}");
            Console.WriteLine(new StackTrace(e, false));
        }
    }
}

static class Check
{
    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!Equals(expected, actual))
            throw new Exception($"{what}: expected {expected}, got {actual}");
    }

    public static void True(bool condition, string what)
    {
        if (!condition)
            throw new Exception(what);
    }
}
