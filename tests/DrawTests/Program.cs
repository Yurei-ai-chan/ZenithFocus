using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;

namespace DrawTests;

static class Program
{
    static int _failed, _count;

    /// <summary>The name of one class, to run nothing else. Null for all.</summary>
    static string _only;

    static int Main(string[] args)
    {
        Run(typeof(JudgeTests));
        if (args.Length > 0)
        {
            RealGame.Use(args[0]);
            UseInstalledMods(args[0]);
            if (args is [_, "fingerprints"])
            {
                PrintFingerprints();
                return 0;
            }
            _only = args.ElementAtOrDefault(1);
            RunGameTests();
        }
        else
        {
            Console.WriteLine("SKIPPED everything that needs the game: pass the tModLoader folder as the first argument.");
        }
        Console.WriteLine($"{_count - _failed}/{_count} passed");
        return _failed == 0 ? 0 : 1;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void UseInstalledMods(string folder) => GuardTests.InstalledMods.UseGameFolder(folder);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void PrintFingerprints()
    {
        EnemyHandlerTests.PrintFingerprints();
        QuietTests.PrintFingerprints();
        FocusTests.PrintFingerprints();
    }

    // On its own, because these classes cannot even be loaded without the game.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void RunGameTests()
    {
        Run(typeof(CheckpointTests));
        Run(typeof(ArenaTests));
        Run(typeof(IdleOutlineTests));
        Run(typeof(ArenaCullTests));
        Run(typeof(ShadowScanTests));
        Run(typeof(MusicScanTests));
        Run(typeof(HiddenPlayerTests));
        Run(typeof(LumenylScanTests));
        Run(typeof(EnemyHandlerTests));
        Run(typeof(QuietTests));
        Run(typeof(FocusTests));
        Run(typeof(ThreadCountTests));
        Run(typeof(TimeTests));
        Run(typeof(TypeTests));
        Run(typeof(WalkTests));
        Run(typeof(HookTests));
        Run(typeof(LayerTests));
        Run(typeof(SceneTests));
        Run(typeof(RealModTests));
    }

    static void Run(Type suite)
    {
        if (_only != null && suite.Name != _only)
            return;
        foreach (var test in suite.GetMethods().Where(method => method.IsStatic && method.GetParameters().Length == 0))
        {
            _count++;
            string name = $"{suite.Name}.{test.Name}";
            try
            {
                test.CreateDelegate<Action>()();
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
}

static class Check
{
    public static void Equal<T>(T expected, T actual, string what)
    {
        if (!Equals(expected, actual))
            throw new Exception($"{what}: expected {expected}, got {actual}");
    }

    public static void Throws<T>(Action action, string what) where T : Exception
    {
        try
        {
            action();
        }
        catch (T)
        {
            return;
        }
        throw new Exception($"{what}: no {typeof(T).Name}");
    }

    public static void True(bool condition, string what)
    {
        if (!condition)
            throw new Exception(what);
    }
}
