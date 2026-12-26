using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text;
using System.Threading;

namespace DrawTests;

/// <summary>Loads the installed game and mods into this process. Nothing is started, and nothing is written to their folders.</summary>
static class RealGame
{
    static string _folder;

    public static void Use(string folder)
    {
        _folder = folder;
        // A mod asks for the same missing one again and again, and looking through the folder takes long.
        var paths = new Dictionary<string, string>();
        AssemblyLoadContext.Default.Resolving += (context, name) =>
        {
            string path;
            lock (paths)
                path = paths.TryGetValue(name.Name, out string known) ? known : paths[name.Name] = Find(name.Name + ".dll");
            return path == null ? null : context.LoadFromAssemblyPath(path);
        };
        Prepare();

        string Find(string file)
        {
            string path = Path.Combine(folder, file);
            if (!File.Exists(path))
            {
                // One library has a build for each system, and an empty shell to compile against.
                path = Directory.EnumerateFiles(Path.Combine(folder, "Libraries"), file, SearchOption.AllDirectories)
                    .OrderByDescending(found => found.Contains(Path.Combine("runtimes", "win"))).FirstOrDefault();
            }
            return path;
        }
    }

    // Without these, Terraria.Main cannot be used at all outside the game.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Prepare()
    {
        Terraria.Program.SavePath = Path.GetTempPath();
        typeof(Terraria.Program).GetProperty(nameof(Terraria.Program.MainThread)).SetValue(null, Thread.CurrentThread);
        // The game asks every hook which mod it belongs to, and that must not fail here for the first time.
        typeof(Terraria.ModLoader.MonoModHooks).GetMethod("Initialize", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
    }

    /// <summary>The newest build of a mod from the workshop folder next to the game. Null when it is not installed.</summary>
    public static Assembly Mod(string name)
    {
        string workshop = Path.Combine(_folder, "..", "..", "workshop", "content", "1281930");
        string file = !Directory.Exists(workshop) ? null : Directory.EnumerateFiles(workshop, name + ".tmod", SearchOption.AllDirectories)
            .MaxBy(path => Version.TryParse(Path.GetFileName(Path.GetDirectoryName(path)), out var version) ? version : new Version());
        return file == null ? null : Assembly.Load(ReadCode(file, name + ".dll"));
    }

    /// <summary>The names of all mods in the workshop folder.</summary>
    public static string[] Installed()
    {
        string workshop = Path.Combine(_folder, "..", "..", "workshop", "content", "1281930");
        return !Directory.Exists(workshop) ? [] : [.. Directory.EnumerateFiles(workshop, "*.tmod", SearchOption.AllDirectories).Select(Path.GetFileNameWithoutExtension).Distinct().Order()];
    }

    static byte[] ReadCode(string path, string name)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        Check.Equal("TMOD", Encoding.ASCII.GetString(reader.ReadBytes(4)), "start of the file");
        reader.ReadString();
        // Hash, signature and length.
        reader.ReadBytes(20 + 256 + 4);
        reader.ReadString();
        reader.ReadString();
        var files = Enumerable.Range(0, reader.ReadInt32()).Select(_ => (Name: reader.ReadString(), Length: reader.ReadInt32(), Stored: reader.ReadInt32())).ToArray();
        foreach (var file in files)
        {
            byte[] stored = reader.ReadBytes(file.Stored);
            if (file.Name != name)
                continue;
            if (file.Stored == file.Length)
                return stored;
            var code = new MemoryStream();
            new DeflateStream(new MemoryStream(stored), CompressionMode.Decompress).CopyTo(code);
            return code.ToArray();
        }
        throw new FileNotFoundException(name);
    }
}
