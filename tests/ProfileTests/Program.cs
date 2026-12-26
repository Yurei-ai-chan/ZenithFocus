using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Threading;
using Mono.Cecil.Cil;
using MonoMod.Cil;
using MonoMod.RuntimeDetour;
using OpCodes = System.Reflection.Emit.OpCodes;

namespace FakeGame
{
    /// <summary>
    /// Burns known amounts of time in known methods and prints them, for test_nettrace.py to compare with the profile.
    ///   ProfileTests [seconds]
    ///   ProfileTests speed seconds idleThreads depth    prints work done per second, to see what a recording costs
    /// </summary>
    static class Program
    {
        static readonly long Ms = Stopwatch.Frequency / 1000;
        static Func<long, long> _modContent;
        static Func<double, double> _tiny;
        static Func<long, long> _dynamic, _lambda;
        static Dictionary<string, long> _spent;

        static int Main(string[] args)
        {
            if (args.Length == 4 && args[0] == "speed") return Speed.Run(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3]));
            double seconds = args.Length > 0 ? double.Parse(args[0]) : 1;

            var context = new AssemblyLoadContext("BurnMod", isCollectible: true);
            Assembly mod = context.LoadFromStream(new MemoryStream(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "BurnMod.dll"))));
            Type content = mod.GetType("BurnMod.Content"), hooks = mod.GetType("BurnMod.Hooks");
            _spent = (Dictionary<string, long>)content.GetField("Spent").GetValue(null);
            _modContent = content.GetMethod("PreUpdate").CreateDelegate<Func<long, long>>();
            _tiny = content.GetMethod("Tiny").CreateDelegate<Func<double, double>>();
            _dynamic = MakeDynamic();
            _lambda = [MethodImpl(MethodImplOptions.NoInlining)] (ticks) =>
            {
                long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
                do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
                Note("lambda", start);
                return x;
            };

            MethodInfo update = typeof(Player).GetMethod("Update");
            using var first = new Hook(update, hooks.GetMethod("First"));
            using var second = new Hook(update, hooks.GetMethod("Second").CreateDelegate<Action<Action<long>, long>>());
            MethodInfo edited = content.GetMethod("Edited");
            void AddCall(ILContext il)
            {
                var c = new ILCursor(il);
                c.Emit(Mono.Cecil.Cil.OpCodes.Ldarg_0);
                c.Emit(Mono.Cecil.Cil.OpCodes.Call, edited);
            }
            using var edit = new ILHook(update, AddCall);
            using var npc = new Hook(typeof(NPC).GetMethod("AI"), hooks.GetMethod("Npc"));
            using var item = new ILHook(typeof(Item).GetMethod("Use"), AddCall);

            new Thread(() => Thread.Sleep(Timeout.Infinite)) { IsBackground = true, Name = "sleeper" }.Start();

            Run(1); // Everything is compiled at its final level after this.
            _spent.Clear();
            long from = Stopwatch.GetTimestamp();
            int frames = Run(seconds);
            long to = Stopwatch.GetTimestamp();
            Console.WriteLine($"window\t{from}\t{to}\t{frames}");
            foreach (var (name, ticks) in _spent) Console.WriteLine($"spent\t{name}\t{ticks * 1000.0 / Stopwatch.Frequency:F2}");
            return 0;
        }

        static int Run(double seconds)
        {
            long end = Stopwatch.GetTimestamp() + (long)(seconds * Stopwatch.Frequency);
            var game = new Microsoft.Xna.Framework.Game();
            int frames = 0;
            for (; Stopwatch.GetTimestamp() < end; frames++) game.Tick(DoUpdate);
            return frames;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void DoUpdate()
        {
            // Without this every frame is the same, samples hit the same few points of it, and short methods get too much or nothing.
            long x = Direct(Random.Shared.NextInt64(3 * Ms));
            x += _dynamic(Ms) + Generic<int>.Burn(Ms) + _lambda(Ms);
            Player.Update(Ms);
            NPC.AI(Ms / 2);
            Item.Use(Ms / 2);
            CallTiny(Ms);
            Checksum(Ms);
            if (x == 0) Console.WriteLine();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long Direct(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
            do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
            Note("FakeGame.Program::Direct", start);
            return x;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void CallTiny(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks;
            double x = 1;
            do { for (int i = 0; i < 100; i++) x = _tiny(x); } while (Stopwatch.GetTimestamp() < end);
            Note("FakeGame.Program::CallTiny", start);
        }

        static readonly byte[] Data = new byte[1 << 17];

        [DllImport("ntdll")] static extern unsafe uint RtlComputeCrc32(uint start, byte* data, int length);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static unsafe void Checksum(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks;
            fixed (byte* data = Data) do { RtlComputeCrc32(0, data, Data.Length); } while (Stopwatch.GetTimestamp() < end);
            Note("FakeGame.Program::Checksum", start);
        }

        /// <summary>The same loop as the others, compiled at run time.</summary>
        static Func<long, long> MakeDynamic()
        {
            var method = new DynamicMethod("BurnDynamic", typeof(long), [typeof(long)], typeof(Program).Module);
            MethodInfo now = typeof(Stopwatch).GetMethod("GetTimestamp");
            ILGenerator il = method.GetILGenerator();
            LocalBuilder start = il.DeclareLocal(typeof(long)), x = il.DeclareLocal(typeof(long)), i = il.DeclareLocal(typeof(int));
            Label outer = il.DefineLabel(), inner = il.DefineLabel();
            il.Emit(OpCodes.Call, now); il.Emit(OpCodes.Stloc, start);
            il.MarkLabel(outer);
            il.Emit(OpCodes.Ldc_I4_0); il.Emit(OpCodes.Stloc, i);
            il.MarkLabel(inner);
            il.Emit(OpCodes.Ldloc, x); il.Emit(OpCodes.Ldc_I8, 31L); il.Emit(OpCodes.Mul); il.Emit(OpCodes.Ldloc, i); il.Emit(OpCodes.Conv_I8); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, x);
            il.Emit(OpCodes.Ldloc, i); il.Emit(OpCodes.Ldc_I4_1); il.Emit(OpCodes.Add); il.Emit(OpCodes.Stloc, i);
            il.Emit(OpCodes.Ldloc, i); il.Emit(OpCodes.Ldc_I4, 4000); il.Emit(OpCodes.Blt, inner);
            il.Emit(OpCodes.Call, now); il.Emit(OpCodes.Ldloc, start); il.Emit(OpCodes.Sub); il.Emit(OpCodes.Ldarg_0); il.Emit(OpCodes.Blt, outer);
            il.Emit(OpCodes.Ldstr, "BurnDynamic"); il.Emit(OpCodes.Ldloc, start); il.Emit(OpCodes.Call, typeof(Program).GetMethod("Note", BindingFlags.Static | BindingFlags.Public));
            il.Emit(OpCodes.Ldloc, x); il.Emit(OpCodes.Ret);
            return method.CreateDelegate<Func<long, long>>();
        }

        public static void Note(string name, long start)
        {
            _spent.TryGetValue(name, out long sum);
            _spent[name] = sum + Stopwatch.GetTimestamp() - start;
        }

        public static long ModContent(long ticks) => _modContent(ticks);
    }

    static class Generic<T>
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static long Burn(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
            do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
            Program.Note("Generic", start);
            return x;
        }
    }

    /// <summary>Hooked twice and IL-edited by the mod, and calls the mod's content.</summary>
    public static class Player
    {
        public static long Sink;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Update(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
            do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
            Program.Note("FakeGame.Player::Update", start);
            Sink = x + Program.ModContent(ticks * 2);
        }
    }

    /// <summary>Hooked, but not edited: the original keeps its name.</summary>
    public static class NPC
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void AI(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
            do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
            Program.Note("FakeGame.NPC::AI", start);
            Player.Sink = x;
        }
    }

    /// <summary>IL-edited, but not hooked.</summary>
    public static class Item
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Use(long ticks)
        {
            long start = Stopwatch.GetTimestamp(), end = start + ticks, x = 1;
            do { for (int i = 0; i < 4000; i++) x = x * 31 + i; } while (Stopwatch.GetTimestamp() < end);
            Program.Note("FakeGame.Item::Use", start);
            Player.Sink = x;
        }
    }

    /// <summary>Works at the end of a call chain that is different every time, like the many paths of a real game.</summary>
    static class Speed
    {
        static int _parked;

        public static int Run(int seconds, int idleThreads, int depth)
        {
            for (int i = 0; i < idleThreads; i++)
            {
                new Thread(() => A(depth, Random.Shared.NextInt64(), Park)) { IsBackground = true }.Start();
            }
            while (Volatile.Read(ref _parked) < idleThreads) Thread.Sleep(10);
            Work(1, depth);
            Console.WriteLine($"speed\t{Work(seconds, depth):F1}");
            return 0;
        }

        static double Work(int seconds, int depth)
        {
            long start = Stopwatch.GetTimestamp(), end = start + seconds * Stopwatch.Frequency, units = 0;
            for (; Stopwatch.GetTimestamp() < end; units++) A(depth, Random.Shared.NextInt64(), Burn);
            return units / Stopwatch.GetElapsedTime(start).TotalSeconds;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long A(int depth, long path, Func<long> last) => (depth == 0 ? last() : (path & 1) == 0 ? A(depth - 1, path >> 1, last) : B(depth - 1, path >> 1, last)) + 1;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static long B(int depth, long path, Func<long> last) => (depth == 0 ? last() : (path & 1) == 0 ? A(depth - 1, path >> 1, last) : B(depth - 1, path >> 1, last)) + 2;

        static long Burn()
        {
            long x = 1;
            for (int i = 0; i < 20000; i++) x = x * 31 + i;
            return x;
        }

        static long Park()
        {
            Interlocked.Increment(ref _parked);
            Thread.Sleep(Timeout.Infinite);
            return 0;
        }
    }
}

namespace Microsoft.Xna.Framework
{
    /// <summary>Waits for the next frame the way FNA does: short sleeps, then spinning.</summary>
    sealed class Game
    {
        static readonly long Target = Stopwatch.Frequency / 60, Sleep = Stopwatch.Frequency / 400;
        long _next = Stopwatch.GetTimestamp();

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void Tick(Action update)
        {
            long start = Stopwatch.GetTimestamp();
            _next = Math.Max(_next + Target, start);
            while (Stopwatch.GetTimestamp() + Sleep < _next) Thread.Sleep(1);
            while (Stopwatch.GetTimestamp() < _next) Thread.SpinWait(1);
            FakeGame.Program.Note("wait", start);
            update();
        }
    }
}
