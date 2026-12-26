using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using Terraria.ModLoader;

namespace GuardTests;

/// <summary>
/// Mods from the Steam Workshop folder next to the game. Their assemblies are loaded the way tModLoader does it, but no
/// mod is started.
/// </summary>
static class InstalledMods
{
    static readonly Dictionary<string, InstalledMod> Loaded = [];
    static Dictionary<string, string> _files = [];

    public static void UseGameFolder(string folder)
    {
        string workshop = Path.Combine(folder, "..", "..", "workshop", "content", "1281930");
        if (!Directory.Exists(workshop))
            return;
        // A mod's folder has one version for each tModLoader version that needs its own. The newest one that is not too new counts.
        _files = Directory.EnumerateFiles(workshop, "*.tmod", SearchOption.AllDirectories)
            .Select(file => (File: file, Mod: Path.GetFileNameWithoutExtension(file), Version: MadeFor(file)))
            .Where(found => found.Version <= BuildInfo.tMLVersion)
            .GroupBy(found => found.Mod).ToDictionary(versions => versions.Key, versions => versions.MaxBy(found => found.Version).File);
    }

    static Version MadeFor(string file) =>
        Version.TryParse(Path.GetFileName(Path.GetDirectoryName(file)), out var version) ? version : new Version(0, 0);

    /// <summary>Returns null when the mod is not installed.</summary>
    public static InstalledMod Find(string name)
    {
        if (!Loaded.TryGetValue(name, out var mod) && _files.TryGetValue(name, out string file))
            Loaded[name] = mod = new InstalledMod(name, file);
        return mod;
    }
}

sealed class InstalledMod : AssemblyLoadContext
{
    readonly Dictionary<string, byte[]> _assemblies = [];

    public string Version { get; }
    public Assembly Code => LoadFromAssemblyName(new AssemblyName(Name));

    /// <summary>The mod loaded once more, with one method in which a false has become true.</summary>
    /// <param name="fromEnd">Where it is, in bytes from the end. The usual place is the result.</param>
    public Assembly With(MethodInfo changed, int fromEnd = 2)
    {
        byte[] code = [.. _assemblies[Name]], il = changed.GetMethodBody().GetILAsByteArray();
        int at = code.AsSpan().IndexOf(il), result = at + il.Length - fromEnd;
        if (at < 0 || code.AsSpan(at + 1).IndexOf(il) >= 0 || OpCodes.Ldc_I4_0.Value != code[result])
            throw new InvalidOperationException(changed.Name);
        code[result] = (byte)OpCodes.Ldc_I4_1.Value;
        var context = new AssemblyLoadContext(Name + " changed", isCollectible: true);
        context.Resolving += (_, name) => InstalledMods.Find(name.Name)?.Code;
        return context.LoadFromStream(new MemoryStream(code));
    }

    public InstalledMod(string name, string path) : base(name, isCollectible: true)
    {
        using var file = new BinaryReader(File.OpenRead(path));
        file.ReadBytes(4); // "TMOD"
        file.ReadString(); // tModLoader version
        file.ReadBytes(20 + 256 + 4); // hash, signature, length
        file.ReadString();
        Version = file.ReadString();
        var entries = new (string Name, int Length, int Packed)[file.ReadInt32()];
        for (int i = 0; i < entries.Length; i++)
            entries[i] = (file.ReadString(), file.ReadInt32(), file.ReadInt32());
        foreach (var entry in entries)
        {
            // Some mods carry a copy of another mod to build against. The game does not load that one.
            bool needed = entry.Name == name + ".dll" || entry.Name.StartsWith("lib/") && entry.Name.EndsWith(".dll");
            if (!needed)
            {
                file.BaseStream.Seek(entry.Packed, SeekOrigin.Current);
                continue;
            }
            var bytes = file.ReadBytes(entry.Packed);
            if (entry.Packed != entry.Length)
            {
                var unpacked = new MemoryStream();
                using (var stream = new DeflateStream(new MemoryStream(bytes), CompressionMode.Decompress))
                    stream.CopyTo(unpacked);
                bytes = unpacked.ToArray();
            }
            _assemblies.Add(Path.GetFileNameWithoutExtension(entry.Name), bytes);
        }
    }

    // The runtime asks only once for each name.
    protected override Assembly Load(AssemblyName name) =>
        _assemblies.TryGetValue(name.Name, out byte[] bytes) ? LoadFromStream(new MemoryStream(bytes)) : InstalledMods.Find(name.Name)?.Code;
}
