using System;
using System.Linq;
using System.Reflection;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>
/// After a mod update: <c>dotnet run -c Release -- review</c> prints today's fingerprint of every reviewed method, and for a
/// changed one also the methods to read. If they are still harmless, add the fingerprint and the version to the list
/// where the method is named: HitRules.cs, HitFilter.cs, HitJump.cs or OptInTest.cs.
/// </summary>
static class Review
{
    public static void Print()
    {
        foreach (var mod in All().GroupBy(reviewed => reviewed.Assembly))
        {
            var installed = InstalledMods.Find(mod.Key);
            Console.WriteLine($"{mod.Key} {installed?.Version ?? "is not installed"}");
            foreach (var reviewed in installed == null ? [] : mod.ToArray())
            {
                var method = Find(reviewed);
                string now = method == null ? "not found" : ReviewedMethod.Fingerprint(method) ?? "none";
                bool same = reviewed.Is(method);
                Console.WriteLine($"  {(same ? "same   " : "CHANGED")} {now}  {reviewed.Type}.{reviewed.Name}");
                if (method != null && !same)
                    Console.WriteLine(ToRead(method));
            }
        }
    }

    static string ToRead(MethodBase method)
    {
        try
        {
            return string.Join("\n", ReviewedMethod.Reach(method).Select(part => $"            {part.DeclaringType}: {part}"));
        }
        catch (Exception e)
        {
            return "            cannot be followed: " + e.Message;
        }
    }

    /// <summary>Everything of other mods that the hit filter and the jump allow, or do not ask, because it was read. Our own tools name no class.</summary>
    public static ReviewedMethod[] All()
    {
        var guard = new PatchManager(_ => { }, _ => { });
        var filter = HitFilter.Create(guard, _ => { });
        HitJump.Create(guard, filter);
        HitFilter.Clear();
        HitJump.Clear();
        return [.. filter.Redirects.SelectMany(redirect => redirect.AllowedEdits), .. filter.Redirects.SelectMany(redirect => redirect.Jump.AllowedEdits),
            .. filter.Dependencies.SelectMany(dependency => dependency.AllowedHooks).Where(reviewed => reviewed.Type != null), .. HitRules.Reviewed,
            OptInTest.Test];
    }

    /// <summary>Null when the mod is not installed or has no such method.</summary>
    public static MethodInfo Find(ReviewedMethod reviewed)
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return InstalledMods.Find(reviewed.Assembly)?.Code.GetType(reviewed.Type)?.GetMethod(reviewed.Name, All);
    }

    /// <summary>What a review of this method would add to a list.</summary>
    public static ReviewedMethod Of(MethodBase method) =>
        new(method.DeclaringType.Assembly.GetName().Name, method.DeclaringType.FullName, method.Name, ReviewedMethod.Fingerprint(method));
}
