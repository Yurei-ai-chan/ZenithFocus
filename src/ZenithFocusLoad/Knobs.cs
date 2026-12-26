using System;

namespace ZenithFocusLoad;

internal enum Knob
{
	Npc,       // modded NPCs: own AI, 200-slot scans, one pass through the vanilla AI function each
	Vnpc,      // vanilla NPCs, half with AI inline in the giant function, half in separate methods
	Target,    // motionless high-life targets, always hittable
	Hit,       // percent of npc+vnpc that can be hit; real bosses mix in many invulnerable parts and minions
	Proj,      // modded projectiles
	Vproj,     // vanilla projectiles, same inline/separate split
	Sub,       // extraUpdates of the modded homing bolts
	Global,    // how many of the 16 GlobalNPC + 16 GlobalProjectile do work
	Alloc,     // KB of short-lived garbage per update
	Restart,   // additive round trips (2 End/Begin pairs) per drawn frame
	Immediate, // dyed sprites drawn in Immediate mode per drawn frame
	Dust,      // total live dust kept up
	Gore,      // total live gore kept up
	Pan,       // camera speed in pixels per update
	Fly,       // player speed on the figure-eight path, 0-100
	Dash,      // player speed on the long zigzag into new terrain, 0-150; wins over Fly
}

internal static class Knobs
{
	public const int Count = 16;

	// Headroom below the 200 / 1000 slots: a full projectile array makes NewProjectile overwrite someone else's slot.
	public const int NpcCap = 180;
	public const int ProjCap = 950;

	public static readonly string[] Names =
		{ "npc", "vnpc", "target", "hit", "proj", "vproj", "sub", "global", "alloc", "restart", "immediate", "dust", "gore", "pan", "fly", "dash" };

	private static readonly int[] Max =
		{ NpcCap, NpcCap, NpcCap, 100, ProjCap, ProjCap, 10, LoadGlobals.ClassCount, 16384, 2000, 6000, 5400, 580, 64, 100, 150 };

	private static readonly int[] values = new int[Count];

	// Hit checks per update = damaging sub-updates x hittable NPCs, where
	//   damaging sub-updates = proj/8 * (4 + 2*(1+sub)) + vproj/8 * 11
	//   hittable             = target + (npc+vnpc) * hit%
	// 1 early game          63 x  12 =    756
	// 2 mid game boss      232 x  14 =  3,248
	// 3 public SCal figure 396 x  26 = 10,296
	// 4 heavier than any published figure 835 x 66 = 55,110
	// 5 meant to break 60 TPS           1703 x 180 = 306,540
	// Alloc, restart and immediate have no published reference: they are guesses that grow with the level.
	private static readonly int[][] Levels =
	{
		//      npc vnpc targ  hit proj vproj sub glob alloc rest  imm  dust gore pan fly dash
		new[] {   0,   0,   0,   0,   0,    0,  0,   0,    0,   0,    0,    0,   0,  0,  0,  0 },
		new[] {  10,  10,   2,  50,  40,   24,  0,   2,    8,   4,   10,  300,  20,  0,  0,  0 },
		new[] {  30,  20,   4,  20, 144,   64,  1,   6,   32,  20,   50, 1000,  60,  0,  0,  0 },
		new[] {  60,  50,   4,  20, 264,   96,  1,  12,  128,  60,  200, 3000, 150,  0,  0,  0 },
		new[] {  80,  60,  10,  40, 448,  200,  2,  16,  512, 200,  800, 4500, 300,  0,  0,  0 },
		new[] { 100,  60,  20, 100, 648,  296,  5,  16, 2048, 800, 3000, 5400, 580,  0,  0,  0 },
	};

	public static int LevelCount => Levels.Length;

	public static int Get(Knob knob) => values[(int)knob];

	/// <summary>Stores the value after clamping and returns what was stored.</summary>
	public static int Set(Knob knob, int value)
	{
		int max = knob switch {
			Knob.Npc or Knob.Vnpc or Knob.Target => NpcCap - (Get(Knob.Npc) + Get(Knob.Vnpc) + Get(Knob.Target) - Get(knob)),
			Knob.Proj or Knob.Vproj => ProjCap - (Get(Knob.Proj) + Get(Knob.Vproj) - Get(knob)),
			_ => Max[(int)knob],
		};
		return values[(int)knob] = Math.Clamp(value, 0, max);
	}

	public static bool TryParse(string name, out Knob knob)
	{
		int i = Array.IndexOf(Names, name);
		knob = (Knob)Math.Max(i, 0);
		return i >= 0;
	}

	public static void SetLevel(int level) => Levels[level].CopyTo(values, 0);

	public static void Reset() => Array.Clear(values);
}
