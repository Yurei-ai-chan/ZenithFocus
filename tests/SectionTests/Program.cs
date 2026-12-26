using System;
using System.Diagnostics;
using System.Linq;

namespace SectionTests;

static class Program
{
    static int _failed;

    static int Main(string[] args)
    {
        var suites = new[] { typeof(PlannerTests), typeof(FlightTests), typeof(SpreadTests) }.ToList();
        if (args.Length > 0)
        {
            RealGame.Load(args[0]);
            suites.Add(typeof(RealGameTests));
        }
        else
        {
            Console.WriteLine("SKIPPED RealGameTests: pass the tModLoader folder as the first argument.");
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

    public static void Near(double expected, double actual, double tolerance, string what)
    {
        if (!(Math.Abs(expected - actual) <= tolerance))
            throw new Exception($"{what}: expected {expected} +- {tolerance}, got {actual}");
    }

    public static void True(bool condition, string what)
    {
        if (!condition)
            throw new Exception(what);
    }
}
