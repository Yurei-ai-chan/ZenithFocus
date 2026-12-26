using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Guard;
using ZenithFocusLab;

namespace DrawTests;

/// <summary>Whether the patches fit the installed mods. A new version of a mod makes this fail, as it turns off the patch.</summary>
static class RealModTests
{
    /// <summary>
    /// Many mods have fields for others that are not installed. /stlab pixels looks at the fields of all classes, and none of
    /// these may stop it. Nothing of the mods runs here.
    /// </summary>
    public static void Every_field_of_every_installed_mod_can_be_looked_at() => LookAtAll(alone: false);

    /// <summary>The worst pack for each of them: all the others are missing. No other pack can miss more.</summary>
    public static void Also_when_every_other_mod_is_missing() => LookAtAll(alone: true);

    static void LookAtAll(bool alone)
    {
        long start = Stopwatch.GetTimestamp();
        TimeTests.Mods.Alone = alone;
        try
        {
            var mods = RealGame.Installed().Select(name => (Name: name, Code: Load(name))).Where(mod => mod.Code != null).ToArray();
            var all = mods.Select(mod => mod.Code).ToHashSet();
            var checkpoint = new Checkpoint(type => all.Contains(type.Assembly), type => type.Namespace?.StartsWith("Microsoft.Xna.Framework.Graphics") == true);
            var shapeOf = typeof(Checkpoint).GetMethod("ShapeOf", BindingFlags.Instance | BindingFlags.NonPublic).CreateDelegate<Func<Type, object>>(checkpoint);
            int statics = 0, classes = 0;
            var failed = new List<string>();
            foreach (var (name, code) in mods)
            {
                Type[] types;
                try
                {
                    types = code.GetTypes();
                }
                // As in the game, which leaves these out too.
                catch (ReflectionTypeLoadException e)
                {
                    types = [.. e.Types.Where(type => type != null)];
                }
                Try(name, () => statics += checkpoint.StaticFields(types).Length);
                foreach (var type in types)
                {
                    Try($"{name} {type.FullName}", () =>
                    {
                        if (type.ContainsGenericParameters || type.IsInterface || type.IsByRefLike)
                            return;
                        shapeOf(type);
                        classes++;
                    });
                }
            }
            Console.WriteLine($"      {mods.Length} mods, {statics} static fields, {classes} classes, {checkpoint.Unreadable} classes not readable, {Stopwatch.GetElapsedTime(start).TotalSeconds:0.0} s. Left out: "
                + string.Join("; ", checkpoint.Unloadable.OrderBy(mod => mod.Key).Select(mod => $"{mod.Value.Fields} of {mod.Key} ({string.Join(", ", mod.Value.Missing)})")));
            Check.True(mods.Length > 0 || RealGame.Installed().Length == 0, "nothing was looked at");
            Check.True(failed.Count == 0, $"{failed.Count} failed: {string.Join(" | ", failed.Take(5))}");

            void Try(string what, Action look)
            {
                try
                {
                    look();
                }
                catch (Exception e)
                {
                    failed.Add($"{what}: {e.GetType().Name}: {e.Message} {string.Join(" <- ", (e.StackTrace ?? "").Split('\n').Take(4).Select(line => line.Trim()))}");
                }
            }
        }
        finally
        {
            TimeTests.Mods.Alone = false;
        }

        Assembly Load(string name)
        {
            try
            {
                return alone ? RealGame.Mod(name) : TimeTests.Mods.Find(name);
            }
            // A pack of pictures or sounds.
            catch (FileNotFoundException)
            {
                return null;
            }
        }
    }

    public static void Idle_outline_fits_CalamityHunt()
    {
        if (RealGame.Mod("CalamityHunt") is not { } mod)
        {
            Console.WriteLine("      SKIPPED: CalamityHunt is not installed");
            return;
        }
        using var guard = new PatchManager(_ => { }, _ => { });
        var patch = IdleOutline.Create(guard, name => name == "CalamityHunt" ? mod : null);
        guard.Register(patch);
        guard.ApplySettings(_ => true);
        guard.Install(new InstallOptions(false, false, _ => false));
        guard.FinishLoading();
        Check.Equal("Active", guard.GetStatus(IdleOutline.Id).ToString(), "status");
        guard.Dispose();
        IdleOutline.Clear();
        foreach (var redirect in patch.Redirects)
            Check.Equal(0, DetourManager.GetDetourInfo(redirect.TargetMethod).ILHooks.Count(), "left on " + redirect.Target);
    }
}
