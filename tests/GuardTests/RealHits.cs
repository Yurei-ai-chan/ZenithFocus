using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Xna.Framework;
using MonoMod.RuntimeDetour;
using ZenithFocus.Adapters.V144;
using Terraria;
using Terraria.ID;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;
using Terraria.Utilities;

namespace GuardTests;

/// <summary>Everything a Damage call left behind.</summary>
sealed record Outcome(byte[] State, string Callbacks, string Thrown, int Hits, int Kills)
{
    public void ExpectSame(Outcome other, string what)
    {
        Check.Equal(Callbacks, other.Callbacks, what + ": callbacks");
        Check.Equal(Thrown, other.Thrown, what + ": exception");
        if (!State.AsSpan().SequenceEqual(other.State))
            throw new Exception($"{what}: {Snapshot.FirstDifference(State, other.State)}");
    }
}

/// <summary>The collision tests that mods have in a scene, next to the game's own.</summary>
enum ModTest
{
    None,

    /// <summary>A test for every projectile that now and then says yes or no.</summary>
    Opinions,

    /// <summary>One like that of CalamityEntropy, see <see cref="TargetMod"/>.</summary>
    Target,
}

/// <summary>
/// Shaped like the global class of CalamityEntropy: every projectile has its own, and with a target it touches whatever is
/// close to that. A hit forgets the target.
/// </summary>
[Autoload(false)]
sealed class TargetMod : GlobalProjectile
{
    public int hittingTarget = -1;

    public override bool InstancePerEntity => true;

    public override bool? Colliding(Projectile projectile, Rectangle projHitbox, Rectangle targetHitbox)
    {
        if (hittingTarget >= 0 && Vector2.Distance(targetHitbox.Center.ToVector2(), Main.npc[hittingTarget].Hitbox.Center.ToVector2()) < 32)
            return true;
        return base.Colliding(projectile, projHitbox, targetHitbox);
    }

    public override void OnHitNPC(Projectile projectile, NPC target, NPC.HitInfo hit, int damageDone) => hittingTarget = -1;

    public static TargetMod Of(Projectile projectile)
    {
        ReadOnlySpan<GlobalProjectile> globals = projectile.EntityGlobals;
        return globals.Length == 0 ? null : globals[0] as TargetMod;
    }
}

/// <summary>
/// Scenes for the real Projectile.Damage, with hits that really cost life and kill. Mods answer the questions, and at every
/// callback they may move, change, wake, spawn or kill any NPC, change the projectile, use random numbers, throw, or start
/// another Damage call. A scene plays out the same way every time, as long as Damage does the same.
/// </summary>
sealed class RealHits : IDisposable
{
    public const int LeftType = 7;

    /// <summary>
    /// The questions leave the NPC they are about alone. HitRules finds mods that do otherwise and then nothing is filtered,
    /// but verify mode would report them.
    /// </summary>
    public bool CarefulQuestions;

    /// <summary>How many NPCs had a position and an offset that do not add up exactly.</summary>
    public static int Rounded;

    static readonly int[] ProjectileTypes = [1, 2, 14];

    /// <summary>Everything the mods were asked and told, with their collision tests, when somebody wants to know.</summary>
    public List<Step> Steps;

    /// <summary>Whether a mod's collision test throws when it is asked about this rectangle.</summary>
    public Predicate<Rectangle> TestThrows = _ => false;

    /// <summary>In a planned scene, the mods answer no for this slot.</summary>
    public int SaysNoTo = -1;

    /// <param name="Test">Null for any other callback.</param>
    /// <param name="Touches">What the test and the rectangles say together.</param>
    public sealed record Step(string What, (Rectangle Hitbox, Rectangle Target)? Test = null, bool Touches = false);

    readonly ModTest _test;

    readonly Entity[] _before = [.. Main.npc, .. Main.projectile, Main.player[0]];
    readonly (UnifiedRandom, uint[][], int) _otherBefore = (Main.rand, Projectile.perIDStaticNPCImmunity, Main.myPlayer);
    readonly List<IDisposable> _hooks = [];
    readonly List<string> _callbacks = [];
    readonly HashSet<int> _asked = [];
    readonly HitMod _projectileMod;
    readonly BeHitMod _npcMod;

    Random _script;
    Action<string, NPC> _mod;
    Projectile _running;
    Rectangle _hitbox;
    int _depth, _hits, _kills, _throwAt;
    bool _changes;

    /// <param name="rule">For every type the filter handles.</param>
    public static HitRules Rules(HitRule rule = HitRule.Rectangles)
    {
        var left = new bool[NPCID.Count];
        left[LeftType] = left[HitRules.EnlargedNpc] = true;
        var rules = Enumerable.Range(0, ProjectileID.Count).Select(type => HitRules.Decide(type, []) == HitRule.Leave ? HitRule.Leave : rule);
        return new(rules.ToArray(), new Type[ProjectileID.Count], left);
    }

    public RealHits(ModTest test = ModTest.None)
    {
        _test = test;
        _projectileMod = new HitMod { Game = this };
        _hooks.Add(new LoadedGlobals<GlobalProjectile>(typeof(ProjectileLoader), ProjectileID.Count, test == ModTest.Target ? [new TargetMod(), _projectileMod] : [_projectileMod]));
        _hooks.Add(new LoadedGlobals<GlobalNPC>(typeof(NPCLoader), NPCID.Count, _npcMod = new BeHitMod { Game = this }));
        // What needs a running game. Loot is a callback like the others.
        Stub("CombatText.NewText", typeof(CombatText).GetMethod("NewText", [typeof(Rectangle), typeof(Color), typeof(string), typeof(bool), typeof(bool)]),
            (Func<Func<Rectangle, Color, string, bool, bool, int>, Rectangle, Color, string, bool, bool, int>)((_, _, _, text, _, _) => { Note("text " + text); return 100; }));
        Stub("NPC.NPCLoot", typeof(NPC).GetMethod("NPCLoot"), (Action<Action<NPC>, NPC>)((_, npc) => { _kills++; Callback("loot", npc); }));
        Stub("Projectile.CutTiles", typeof(Projectile).GetMethod("CutTiles", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
            (Action<Action<Projectile>, Projectile>)((_, _) => { }));
        Stub("Gore.NewGore", typeof(Gore).GetMethod("NewGore", [typeof(Terraria.DataStructures.IEntitySource), typeof(Vector2), typeof(Vector2), typeof(int), typeof(float)]),
            (Func<Func<Terraria.DataStructures.IEntitySource, Vector2, Vector2, int, float, int>, Terraria.DataStructures.IEntitySource, Vector2, Vector2, int, float, int>)((_, _, _, _, type, _) => { Note("gore " + type); return 0; }));
        Stub("BuffLoader.ReApply", typeof(BuffLoader).GetMethod("ReApply", [typeof(int), typeof(NPC), typeof(int), typeof(int)]),
            (Func<Func<int, NPC, int, int, bool>, int, NPC, int, int, bool>)((_, _, _, _, _) => false));
        Stub("Player.TakeDamageFromJellyfish", typeof(Player).GetMethod("TakeDamageFromJellyfish"),
            (Action<Action<Player, int>, Player, int>)((_, _, npc) => Callback("jellyfish", Main.npc[npc])));
        // After the NPCs the loop comes to the players, and a mod's test may say that they touch.
        var hurt = typeof(Player).GetMethod("Hurt", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, [typeof(Terraria.DataStructures.PlayerDeathReason), typeof(int), typeof(int), typeof(bool), typeof(bool), typeof(bool), typeof(int), typeof(bool), typeof(float)]);
        Stub("Player.Hurt", hurt, (Func<Func<Player, Terraria.DataStructures.PlayerDeathReason, int, int, bool, bool, bool, int, bool, float, double>, Player, Terraria.DataStructures.PlayerDeathReason, int, int, bool, bool, bool, int, bool, float, double>)((_, _, _, damage, _, _, _, _, _, _, _) => { Note("player hurt " + damage); return 0; }));
        Stub("Player.HasNPCBannerBuff", typeof(Player).GetMethod("HasNPCBannerBuff"), (Func<Func<Player, int, bool>, Player, int, bool>)((_, _, _) => false));
        Projectile.perIDStaticNPCImmunity = Enumerable.Range(0, ProjectileID.Count).Select(_ => new uint[Main.maxNPCs]).ToArray();
        Main.myPlayer = 0;
        // What spawning gore or dust gives back outside of a world.
        Main.gore[0] ??= new Gore();
        Main.dust[6000] ??= new Dust();
    }

    void Stub(string name, MethodBase method, Delegate with)
    {
        Check.True(method != null, name + " not found");
        _hooks.Add(new Hook(method, with));
    }

    public void Dispose()
    {
        _hooks.ForEach(hook => hook.Dispose());
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = (NPC)_before[i];
        for (int i = 0; i < Main.projectile.Length; i++)
            Main.projectile[i] = (Projectile)_before[Main.npc.Length + i];
        Main.player[0] = (Player)_before[^1];
        (Main.rand, Projectile.perIDStaticNPCImmunity, Main.myPlayer) = _otherBefore;
    }

    /// <param name="throwAt">The callback that throws, or none.</param>
    public Outcome Play(int scene, int throwAt = -1)
    {
        SetUp(scene);
        _throwAt = throwAt;
        return Finish();
    }

    void SetUp(int scene)
    {
        var random = new Random(scene);
        Main.rand = new UnifiedRandom(scene);
        _script = new Random(scene);
        (_depth, _hits, _kills, _throwAt, _mod) = (0, 0, 0, -1, null);
        _callbacks.Clear();
        _changes = random.Next(8) != 0;

        var player = Main.player[0] = new Player { whoAmI = 0, active = true, position = new Vector2(random.Next(4000), 9000) };
        for (int i = 0; i < Main.maxNPCs; i++)
            player.meleeNPCHitCooldown[i] = random.Next(6) == 0 ? 5 : 0;

        double crowd = random.Next(4) == 0 ? 1 : random.NextDouble();
        int near = random.Next(2, 40);
        for (int i = 0; i < Main.npc.Length; i++)
            Main.npc[i] = NewNpc(random, i, random.NextDouble() < crowd, random.Next(100) < near);
        // A worm: every hit goes to the head.
        int head = random.Next(100);
        for (int i = head + 1; random.Next(3) != 0 && i < head + 30; i++)
            (Main.npc[i].realLife, Main.npc[i].active) = (head, true);

        for (int i = 0; i < Main.projectile.Length; i++)
        {
            if (i < 8)
                Main.projectile[i] = NewProjectile(random, i);
            else if (Main.projectile[i] is not { active: false, type: 0 })
                Main.projectile[i] = new Projectile { whoAmI = i };
        }
        foreach (int type in ProjectileTypes)
        {
            for (int i = 0; i < Main.maxNPCs; i++)
                Projectile.perIDStaticNPCImmunity[type][i] = random.Next(6) == 0 ? Main.GameUpdateCount + 5 : 0;
        }
        if (_test != ModTest.None)
            Widen(random);
    }

    /// <summary>
    /// Everything else that makes the loop go past an NPC before the question, because the jump has to know it when it asks
    /// mods. And the ways to another callback without a hit.
    /// </summary>
    void Widen(Random random)
    {
        var shot = Main.projectile[0];
        shot.usesIDStaticNPCImmunity |= random.Next(4) == 0;
        (shot.npcProj, shot.trap) = (random.Next(10) == 0, random.Next(10) == 0);
        if (random.Next(5) == 0)
        {
            shot.type = random.Next(626, 629);
            shot.usesLocalNPCImmunity = random.Next(4) != 0;
            // Without a head they use their own immunity.
            if (random.Next(4) != 0)
                Main.projectile[random.Next(1, 8)].type = 625;
        }
        else if (random.Next(2) == 0)
        {
            shot.aiStyle = 75;
        }
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            var npc = Main.npc[i];
            if (random.Next(8) == 0)
                (npc.type, npc.dontTakeDamage) = (NPCID.BlueJellyfish, random.Next(3) != 0);
            if (random.Next(15) == 0)
                (npc.aiStyle, npc.ai[2]) = (NPCAIStyleID.Fairy, random.Next(4));
            for (int type = 625; type <= 628; type++)
                Projectile.perIDStaticNPCImmunity[type][i] = random.Next(6) == 0 ? Main.GameUpdateCount + 5 : 0;
        }
        for (int i = 0; _test == ModTest.Target && i < 8; i++)
            SetTarget(random, Main.projectile[i]);
    }

    static void SetTarget(Random random, Projectile projectile) =>
        TargetMod.Of(projectile).hittingTarget = random.Next(2) == 0 ? -1 : random.Next(Main.maxNPCs);

    /// <summary>A planned scene: the mod gets every callback with its name, answers nothing, and all NPCs start like this one.</summary>
    public Outcome Play(Action<NPC> npc, Action<string, NPC> mod, Action<Projectile> projectile = null)
    {
        SetUp(0);
        _mod = mod;
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            Main.npc[i] = WithGlobals(new NPC { whoAmI = i, type = 1, width = 10, height = 10, life = 5000, lifeMax = 5000, position = new Vector2(500, 0) });
            npc(Main.npc[i]);
        }
        var shot = Main.projectile[0] = WithTarget(new Projectile { type = 1, aiStyle = 1, active = true, owner = 0, friendly = true, width = 10, height = 10, damage = 20, penetrate = -1, maxPenetrate = -1 });
        shot.usesLocalNPCImmunity = true;
        projectile?.Invoke(shot);
        return Finish();
    }

    Outcome Finish()
    {
        string thrown = "";
        try
        {
            Fire(Main.projectile[0]);
        }
        catch (ScriptException e)
        {
            thrown = e.Message;
        }
        if (_test == ModTest.Target)
            Note("targets " + string.Join(" ", Enumerable.Range(0, 8).Select(i => TargetMod.Of(Main.projectile[i])?.hittingTarget)));
        return new(Snapshot.Take(), string.Join("\n", _callbacks), thrown, _hits, _kills);
    }

    static NPC NewNpc(Random random, int slot, bool active, bool near)
    {
        int life = random.Next(1, 400);
        var npc = new NPC
        {
            whoAmI = slot,
            active = active,
            type = random.Next(20) switch { 0 => LeftType, 1 => HitRules.EnlargedNpc, < 10 => 1, _ => 3 },
            width = random.Next(1, 70),
            height = random.Next(1, 70),
            life = life,
            lifeMax = life + random.Next(200),
            defense = random.Next(20),
            knockBackResist = random.NextSingle(),
            friendly = random.Next(12) == 0,
            dontTakeDamage = random.Next(10) == 0,
            immortal = random.Next(20) == 0,
            netOffset = random.Next(5) == 0 ? Offset(random) : Vector2.Zero,
        };
        npc.position = near ? NearProjectile(random) : new Vector2(random.Next(8000) + random.NextSingle(), 5200 + random.Next(800));
        if (random.Next(40) == 0)
            npc.position.Y = -0f;
        if (npc.position + npc.netOffset - npc.netOffset != npc.position)
            Rounded++;
        npc.immune[0] = random.Next(6) == 0 ? 5 : 0;
        return WithGlobals(npc);
    }

    static Vector2 NearProjectile(Random random) => new(4000 + random.Next(-60, 60) + random.NextSingle(), 5000 + random.Next(-60, 60) + random.NextSingle());

    /// <summary>
    /// The game adds it to the position and takes it away again, and most of these cost the last bit. In single player only a
    /// few mods set it, to make a boss shake: by up to 2.2 in any direction, along a sine, by 5 times a strength, or by -3.
    /// </summary>
    static Vector2 Offset(Random random) => random.Next(8) switch
    {
        0 => new Vector2(-0f, 0),
        1 => new Vector2(0, -0f),
        2 => new Vector2(float.NaN, 0),
        3 => new Vector2(MathF.Sin(random.Next(100) * 1.9f) * 2, 0),
        4 => new Vector2(MathF.Sin(random.Next(100)), MathF.Cos(random.Next(100))) * 5 * random.NextSingle(),
        5 => new Vector2(-3, 0),
        6 => new Vector2(random.Next(-90, 90), random.Next(-90, 90)),
        _ => new Vector2(random.NextSingle() * 4.4f - 2.2f, random.NextSingle() * 4.4f - 2.2f),
    };

    Projectile NewProjectile(Random random, int slot)
    {
        int type = ProjectileTypes[random.Next(ProjectileTypes.Length)];
        int penetrate = random.Next(3) == 0 ? random.Next(1, 5) : -1;
        var projectile = new Projectile
        {
            whoAmI = slot,
            active = true,
            type = type,
            aiStyle = 1,
            owner = 0,
            friendly = random.Next(8) != 0,
            hostile = random.Next(8) == 0,
            damage = random.Next(1, 200),
            knockBack = random.Next(8),
            width = random.Next(5, 90),
            height = random.Next(5, 90),
            position = new Vector2(4000 + random.Next(-20, 20) + random.NextSingle(), 5000 + random.Next(-20, 20)),
            velocity = new Vector2(random.Next(-9, 9), random.Next(-9, 9)),
            penetrate = penetrate,
            maxPenetrate = penetrate,
            timeLeft = 100,
            localNPCHitCooldown = random.Next(-1, 12),
            idStaticNPCHitCooldown = random.Next(1, 12),
            usesOwnerMeleeHitCD = random.Next(8) == 0,
            DamageType = random.Next(2) == 0 ? DamageClass.Default : DamageClass.Ranged,
        };
        projectile.usesLocalNPCImmunity = random.Next(3) == 0;
        projectile.usesIDStaticNPCImmunity = !projectile.usesLocalNPCImmunity && random.Next(3) == 0;
        for (int i = 0; i < Main.maxNPCs; i++)
            projectile.localNPCImmunity[i] = random.Next(6) == 0 ? 4 : 0;
        return WithTarget(projectile);
    }

    Projectile WithTarget(Projectile projectile)
    {
        WithGlobals(projectile);
        if (_test == ModTest.Target)
            Globals(typeof(Projectile)).SetValue(projectile, new GlobalProjectile[] { new TargetMod() });
        return projectile;
    }

    /// <summary>Without this list, which the game makes with the entity, tModLoader calls no global hooks for it.</summary>
    public static T WithGlobals<T>(T entity) where T : Entity
    {
        var globals = Globals(typeof(T));
        globals.SetValue(entity, Array.CreateInstance(globals.FieldType.GetElementType(), 0));
        return entity;
    }

    static FieldInfo Globals(Type entity) => entity.GetField("_globals", BindingFlags.Instance | BindingFlags.NonPublic);

    void Fire(Projectile projectile)
    {
        var outer = (_running, _hitbox);
        _depth++;
        try
        {
            projectile.Damage();
        }
        finally
        {
            _depth--;
            (_running, _hitbox) = outer;
        }
    }

    // ---- What the mods do ----

    void Note(string what)
    {
        _callbacks.Add(what);
        Steps?.Add(new(what));
    }

    bool? Question(string name, Projectile projectile, NPC npc)
    {
        // The filter leaves out the questions about NPCs that are apart, so these must do nothing here.
        bool matters = ReferenceEquals(projectile, _running) && Touches(projectile, _hitbox, Box(npc));
        if (_mod != null)
        {
            if (matters || npc.type == LeftType)
                Callback(name, npc, projectile);
            return npc.whoAmI == SaysNoTo ? false : null;
        }
        if (!matters && npc.type != LeftType && npc.type != HitRules.EnlargedNpc)
            return null;
        bool first = _asked.Add(npc.whoAmI);
        try
        {
            Callback(name, npc, projectile);
        }
        finally
        {
            if (first)
                _asked.Remove(npc.whoAmI);
        }
        return _script.Next(5) switch { 0 => false, 1 or 2 => true, _ => null };
    }

    /// <summary>What the tests of the mods and the rectangles say together.</summary>
    bool Touches(Projectile projectile, Rectangle hitbox, Rectangle target) =>
        (_test switch
        {
            ModTest.Opinions => Opinion(hitbox, target),
            ModTest.Target => TargetMod.Of(projectile)?.Colliding(projectile, hitbox, target),
            _ => null,
        }) ?? hitbox.Intersects(target);

    static bool? Opinion(Rectangle hitbox, Rectangle target) =>
        (hitbox.X + target.X * 31 + target.Y * 7 + target.Width & 63) switch { < 2 => true, < 6 => false, _ => null };

    bool? Test(Projectile projectile, Rectangle hitbox, Rectangle target)
    {
        Steps?.Add(new($"test of projectile {projectile.whoAmI}, depth {_depth}", (hitbox, target), Touches(projectile, hitbox, target)));
        if (TestThrows(target))
            throw new ScriptException("test");
        return _test == ModTest.Opinions ? Opinion(hitbox, target) : null;
    }

    static Rectangle Box(NPC npc) =>
        new((int)(npc.position.X + npc.netOffset.X), (int)(npc.position.Y + npc.netOffset.Y), npc.width, npc.height);

    void Callback(string name, NPC npc, Projectile projectile = null)
    {
        Note($"{name} npc {npc.whoAmI} type {npc.type} life {npc.life}, projectile {projectile?.whoAmI} type {projectile?.type}, depth {_depth}");
        if (_mod != null)
        {
            _mod(name, npc);
            return;
        }
        if (_throwAt >= 0 && _callbacks.Count >= _throwAt)
        {
            _throwAt = -1;
            throw new ScriptException($"{name} at {_callbacks.Count}");
        }
        while (_changes && _callbacks.Count < 400 && _script.Next(100) < 45)
            Change(npc.whoAmI);
    }

    void Change(int current)
    {
        // Lower and higher indices, often close by.
        int slot = _script.Next(3) == 0 ? _script.Next(Main.maxNPCs) : Math.Clamp(current + _script.Next(-6, 25), 0, Main.maxNPCs - 1);
        var npc = Main.npc[slot];
        var projectile = Main.projectile[_script.Next(4) == 0 ? _script.Next(8) : 0];
        int what = _script.Next(_test == ModTest.None ? 21 : 26);
        Note($"  change {what} of {slot}");
        // A target makes other NPCs matter for the answer as well.
        if (CarefulQuestions && (_asked.Contains(slot) || _asked.Count > 0 && _test == ModTest.Target))
            return;
        switch (what)
        {
            case 0: npc.position = NearProjectile(_script); break;
            case 1: npc.position.X += 3000; break;
            case 2: npc.active = !npc.active; break;
            case 3: (npc.active, npc.position) = (true, NearProjectile(_script)); break;
            case 4: npc.netOffset = _script.Next(4) == 0 ? Vector2.Zero : Offset(_script); break;
            case 5: npc.width = _script.Next(1, 400); break;
            case 6: npc.height = _script.Next(1, 400); break;
            case 7: npc.type = npc.type == LeftType ? 1 : LeftType; break;
            case 8: npc.dontTakeDamage = !npc.dontTakeDamage; break;
            case 9: npc.friendly = !npc.friendly; break;
            case 10: projectile.localNPCImmunity[slot] = npc.immune[0] = _script.Next(2) * 9; break;
            // As NPC.NewNPC does it: another object in the first free slot.
            case 11:
                int free = Array.FindIndex(Main.npc, 0, Main.maxNPCs, npc => !npc.active && !(CarefulQuestions && _asked.Contains(npc.whoAmI)));
                if (free >= 0)
                    Main.npc[free] = NewNpc(_script, free, true, _script.Next(2) == 0);
                break;
            case 12:
                if (npc.active && _depth < 3)
                    npc.StrikeInstantKill();
                break;
            case 13: Main.rand.Next(100); break;
            case 14: projectile.type = ProjectileTypes[_script.Next(ProjectileTypes.Length)]; break;
            case 15: projectile.position.X += _script.Next(-200, 200); break;
            case 16: projectile.aiStyle = projectile.aiStyle == 1 ? 2 : 1; break;
            case 17: projectile.penetrate = _script.Next(1, 5); break;
            case 18: projectile.usesLocalNPCImmunity = !projectile.usesLocalNPCImmunity; break;
            // An explosion of this projectile, or a hit of another one.
            case 19 or 20:
                if (_depth >= 3)
                    break;
                var (position, width, height) = (projectile.position, projectile.width, projectile.height);
                (projectile.position, projectile.width, projectile.height) = (NearProjectile(_script), _script.Next(10, 200), _script.Next(10, 200));
                try
                {
                    Fire(projectile);
                }
                catch (ScriptException) when (_script.Next(2) == 0)
                {
                    Note("caught");
                }
                (projectile.position, projectile.width, projectile.height) = (position, width, height);
                break;
            case 21: projectile.usesIDStaticNPCImmunity = !projectile.usesIDStaticNPCImmunity; break;
            case 22: projectile.usesOwnerMeleeHitCD = !projectile.usesOwnerMeleeHitCD; break;
            case 23: (npc.aiStyle, npc.ai[2]) = (NPCAIStyleID.Fairy, _script.Next(4)); break;
            // As the battering ram of CalamityEntropy does it.
            case 24:
                if (_test == ModTest.Target)
                    SetTarget(_script, projectile);
                break;
            // As NewProjectile does it when all slots are taken: the same object starts over as another projectile.
            case 25: StartOver(projectile); break;
        }
    }

    void StartOver(Projectile projectile)
    {
        projectile.localNPCImmunity = new int[Main.maxNPCs];
        projectile.type = ProjectileTypes[_script.Next(ProjectileTypes.Length)];
        projectile.aiStyle = 1;
        projectile.position = NearProjectile(_script);
        (projectile.width, projectile.height) = (_script.Next(5, 90), _script.Next(5, 90));
        (projectile.usesLocalNPCImmunity, projectile.usesIDStaticNPCImmunity, projectile.usesOwnerMeleeHitCD) = (false, false, false);
        WithTarget(projectile);
        if (_test == ModTest.Target)
            SetTarget(_script, projectile);
    }

    sealed class ScriptException(string message) : Exception(message);

    [Autoload(false)]
    sealed class HitMod : GlobalProjectile
    {
        public RealHits Game;

        public override void ModifyDamageHitbox(Projectile projectile, ref Rectangle hitbox)
        {
            if (Game._mod == null && projectile.width % 3 == 0)
                hitbox.Inflate(12, 5);
            (Game._running, Game._hitbox) = (projectile, hitbox);
        }

        public override bool? CanHitNPC(Projectile projectile, NPC target) => Game.Question("CanHitNPC", projectile, target);

        public override bool? Colliding(Projectile projectile, Rectangle projHitbox, Rectangle targetHitbox) =>
            Game.Test(projectile, projHitbox, targetHitbox);

        public override void ModifyHitNPC(Projectile projectile, NPC target, ref NPC.HitModifiers modifiers)
        {
            modifiers.FlatBonusDamage += Game._mod == null ? Game._script.Next(30) : 0;
            Game.Callback("ModifyHitNPC", target, projectile);
        }

        public override void OnHitNPC(Projectile projectile, NPC target, NPC.HitInfo hit, int damageDone)
        {
            Game._hits++;
            Game.Callback($"OnHitNPC {damageDone} crit {hit.Crit}", target, projectile);
        }
    }

    [Autoload(false)]
    sealed class BeHitMod : GlobalNPC
    {
        public RealHits Game;

        public override bool? CanBeHitByProjectile(NPC npc, Projectile projectile) => Game.Question("CanBeHitByProjectile", projectile, npc);

        public override void ModifyIncomingHit(NPC npc, ref NPC.HitModifiers modifiers) => Game.Callback("ModifyIncomingHit", npc);

        public override void ModifyHitByProjectile(NPC npc, Projectile projectile, ref NPC.HitModifiers modifiers) =>
            Game.Callback("ModifyHitByProjectile", npc, projectile);

        public override void OnHitByProjectile(NPC npc, Projectile projectile, NPC.HitInfo hit, int damageDone) =>
            Game.Callback("OnHitByProjectile", npc, projectile);

        public override void HitEffect(NPC npc, NPC.HitInfo hit) => Game.Callback("HitEffect", npc);

        public override bool CheckDead(NPC npc)
        {
            Game.Callback("CheckDead", npc);
            return Game._mod != null || Game._script.Next(10) != 0;
        }
    }
}

/// <summary>Puts global classes where tModLoader keeps the loaded ones, so that it calls their hooks as in the game.</summary>
sealed class LoadedGlobals<TGlobal> : IDisposable where TGlobal : GlobalType<TGlobal>
{
    const BindingFlags All = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    readonly Type _loader;
    readonly List<Action> _restore = [];

    /// <param name="all">Those with an instance for each entity first: their place is also the one in the entity's list.</param>
    public LoadedGlobals(Type loader, int types, params TGlobal[] all)
    {
        _loader = loader;
        for (int i = 0; i < all.Length; i++)
            typeof(GlobalType<TGlobal>).GetField("<PerEntityIndex>k__BackingField", All).SetValue(all[i], (short)(all[i].InstancePerEntity ? i : -1));
        Set(typeof(GlobalList<TGlobal>), "<Globals>k__BackingField", all);
        Set(typeof(GlobalList<TGlobal>), "<EntityTypeCount>k__BackingField", types);
        Set(typeof(GlobalTypeLookups<TGlobal>), "_globalsForType", Enumerable.Repeat(all, types).ToArray());
        Set(typeof(GlobalTypeLookups<TGlobal>), "<Initialized>k__BackingField", true);
        UpdateHooks();
    }

    public void Dispose()
    {
        _restore.ForEach(restore => restore());
        UpdateHooks();
    }

    void Set(Type owner, string name, object value)
    {
        var field = owner.GetField(name, All);
        object before = field.GetValue(null);
        field.SetValue(null, value);
        _restore.Add(() => field.SetValue(null, before));
    }

    void UpdateHooks()
    {
        foreach (var field in _loader.GetFields(All).Where(field => field.IsStatic && field.FieldType == typeof(GlobalHookList<TGlobal>)))
            field.FieldType.GetMethod("Update", All).Invoke(field.GetValue(null), null);
    }
}

/// <summary>
/// All fields of all NPCs and projectiles, the player and the random numbers. Of other objects it only knows whether they are
/// there, because an NPC or projectile owns nothing but arrays.
/// </summary>
static class Snapshot
{
    static readonly Dictionary<Type, string[]> _names = [];

    static readonly Action<object, BinaryWriter>[] Npc = Writers(typeof(NPC)), Shot = Writers(typeof(Projectile)),
        Player = Writers(typeof(Player)), Numbers = Writers(typeof(UnifiedRandom));

    public static byte[] Take()
    {
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        Walk((_, _, write) => write(writer));
        return stream.ToArray();
    }

    /// <summary>Only right for the last snapshot that was taken: it finds the place by taking it again.</summary>
    public static string FirstDifference(byte[] expected, byte[] actual)
    {
        int at = expected.AsSpan().CommonPrefixLength(actual);
        var stream = new MemoryStream();
        var writer = new BinaryWriter(stream);
        string found = null;
        Walk((what, field, write) =>
        {
            write(writer);
            if (found == null && stream.Position > at)
                found = $"{what}, {field}";
        });
        return $"byte {at} differs: {found}";
    }

    static void Walk(Action<string, string, Action<BinaryWriter>> visit)
    {
        for (int i = 0; i < Main.npc.Length; i++)
            Each("NPC " + i, Main.npc[i], typeof(NPC), Npc);
        for (int i = 0; i < 60; i++)
            Each("projectile " + i, Main.projectile[i], typeof(Projectile), Shot);
        Each("player", Main.player[0], typeof(Player), Player);
        Each("random numbers", Main.rand, typeof(UnifiedRandom), Numbers);
        foreach (int type in new[] { 1, 2, 14, 626 })
            visit("immunity", "type " + type, writer => Write(writer, Projectile.perIDStaticNPCImmunity[type]));

        void Each(string what, object from, Type type, Action<object, BinaryWriter>[] fields)
        {
            for (int i = 0; i < fields.Length; i++)
                visit(what, _names[type][i], writer => fields[i](from, writer));
        }
    }

    static Action<object, BinaryWriter>[] Writers(Type type)
    {
        var fields = new List<FieldInfo>();
        for (var owner = type; owner != typeof(object); owner = owner.BaseType)
            fields.AddRange(owner.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
        _names[type] = fields.Select(field => field.Name).ToArray();
        return fields.Select(field =>
        {
            var from = Expression.Parameter(typeof(object));
            var writer = Expression.Parameter(typeof(BinaryWriter));
            var value = Expression.Field(Expression.Convert(from, field.DeclaringType), field);
            var kind = field.FieldType;
            string method = kind.IsArray && IsPlain(kind.GetElementType()) ? nameof(Write) : IsPlain(kind) ? nameof(WriteOne) : nameof(WriteOther);
            var write = typeof(Snapshot).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic);
            if (write.IsGenericMethod)
                write = write.MakeGenericMethod(kind.IsArray ? kind.GetElementType() : kind);
            Expression argument = method == nameof(WriteOther) ? Expression.Convert(value, typeof(object)) : value;
            return Expression.Lambda<Action<object, BinaryWriter>>(Expression.Call(write, writer, argument), from, writer).Compile();
        }).ToArray();
    }

    static bool IsPlain(Type type) =>
        !(bool)typeof(RuntimeHelpers).GetMethod(nameof(RuntimeHelpers.IsReferenceOrContainsReferences)).MakeGenericMethod(type).Invoke(null, null);

    static void Write<T>(BinaryWriter writer, T[] values)
    {
        writer.Write(values?.Length ?? -1);
        if (values != null)
            writer.Write(Bytes(ref MemoryMarshal.GetArrayDataReference(values), values.Length));
    }

    static void WriteOne<T>(BinaryWriter writer, T value) => writer.Write(Bytes(ref value, 1));

    static ReadOnlySpan<byte> Bytes<T>(ref T first, int count) =>
        MemoryMarshal.CreateReadOnlySpan(ref Unsafe.As<T, byte>(ref first), count * Unsafe.SizeOf<T>());

    static void WriteOther(BinaryWriter writer, object value) =>
        writer.Write(value switch { null => "null", string text => text, _ => value.GetType().Name });
}
