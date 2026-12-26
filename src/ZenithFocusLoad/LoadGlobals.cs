using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Terraria;
using Terraria.DataStructures;
using Terraria.ModLoader;

namespace ZenithFocusLoad;

// 16 GlobalNPC + 16 GlobalProjectile, four of each kind below. Every class is always called once registered: past the
// "global" knob it returns at once but still costs the empty call. So they are only registered when STL_GLOBALS=1 or the
// config asks for them. ZenithFocusBench writes into every recording whether they are, and knows them by their names.

internal static class LoadGlobals
{
	public const int ClassCount = 16;

	public static bool On(int index) => index < Knobs.Get(Knob.Global);

	/// <summary>Per-type tuning table, as balance and difficulty mods keep them.</summary>
	public static readonly Dictionary<int, float> Tuning = BuildTuning();

	private static Dictionary<int, float> BuildTuning()
	{
		var table = new Dictionary<int, float>();
		for (int type = 1; type < 400; type += 2)
			table[type] = 1f + type % 7 * 0.05f;
		return table;
	}
}

/// <summary>Custom debuffs and damage over time: per-entity data, timers ticked every update.</summary>
public abstract class StatusNpc : GlobalNPC
{
	protected abstract int Index { get; }

	private int burn, slow, marked;
	private float slowPower;

	public override bool InstancePerEntity => true;

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override void ResetEffects(NPC npc)
	{
		if (LoadGlobals.On(Index))
			slowPower = slow > 0 ? 0.9f : 1f;
	}

	public override void PostAI(NPC npc)
	{
		if (!LoadGlobals.On(Index))
			return;
		if (burn > 0)
			burn--;
		if (slow > 0)
			slow--;
		if (marked > 0)
			marked--;
	}

	public override void OnHitByProjectile(NPC npc, Projectile projectile, NPC.HitInfo hit, int damageDone)
	{
		if (!LoadGlobals.On(Index))
			return;
		burn = 120;
		slow = 60;
		marked = 30;
	}

	public override void DrawEffects(NPC npc, ref Color drawColor)
	{
		if (LoadGlobals.On(Index) && burn > 0)
			drawColor = Color.Lerp(drawColor, Color.OrangeRed, 0.1f * slowPower);
	}
}

/// <summary>Boss behaviour overhauls: a type lookup before and after every AI call.</summary>
public abstract class BehaviorNpc : GlobalNPC
{
	private static int bosses;

	protected abstract int Index { get; }

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override bool PreAI(NPC npc)
	{
		if (LoadGlobals.On(Index) && LoadGlobals.Tuning.TryGetValue(npc.type, out float rate) && npc.boss && rate > 1f)
			bosses++;
		return true;
	}

	public override void AI(NPC npc)
	{
		if (LoadGlobals.On(Index) && !npc.noGravity && npc.velocity.Y > 16f)
			npc.velocity.Y = 16f;
	}
}

/// <summary>Immunity rules and damage reduction. CanBeHitByProjectile runs once for every hit check.</summary>
public abstract class HitRulesNpc : GlobalNPC
{
	protected abstract int Index { get; }

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override bool? CanBeHitByProjectile(NPC npc, Projectile projectile)
	{
		if (LoadGlobals.On(Index) && npc.immortal && projectile.trap && npc.realLife >= 0)
			return false;
		return null;
	}

	public override void ModifyIncomingHit(NPC npc, ref NPC.HitModifiers modifiers)
	{
		if (LoadGlobals.On(Index) && LoadGlobals.Tuning.TryGetValue(npc.type, out float rate))
			modifiers.FinalDamage *= 1f / rate;
	}
}

/// <summary>Retextures and overlays: draw hooks on every NPC, most of which decide to do nothing.</summary>
public abstract class VisualNpc : GlobalNPC
{
	protected abstract int Index { get; }

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	// Nothing we spawn is hidden, so this always looks the type up and always says yes.
	public override bool PreDraw(NPC npc, SpriteBatch spriteBatch, Vector2 screenPos, Color drawColor)
		=> !LoadGlobals.On(Index) || LoadGlobals.Tuning.ContainsKey(npc.type) || !npc.hide;

	public override void FindFrame(NPC npc, int frameHeight)
	{
		if (LoadGlobals.On(Index) && npc.frame.Y < 0)
			npc.frame.Y = 0;
	}

	public override Color? GetAlpha(NPC npc, Color drawColor) => null;
}

/// <summary>Per-projectile bookkeeping: who fired it, how long it has lived.</summary>
public abstract class StatusProjectile : GlobalProjectile
{
	protected abstract int Index { get; }

	private int age, hits;
	private bool fromNpc;

	public override bool InstancePerEntity => true;

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override void OnSpawn(Projectile projectile, IEntitySource source)
	{
		if (LoadGlobals.On(Index))
			fromNpc = source is EntitySource_Parent { Entity: NPC };
	}

	public override void PostAI(Projectile projectile)
	{
		if (LoadGlobals.On(Index) && ++age > 3600 && fromNpc)
			age = hits;
	}

	public override void OnHitNPC(Projectile projectile, NPC target, NPC.HitInfo hit, int damageDone)
	{
		if (LoadGlobals.On(Index))
			hits++;
	}
}

/// <summary>Weapon and boss projectile changes: a type lookup on every sub-update.</summary>
public abstract class BehaviorProjectile : GlobalProjectile
{
	private static float seen;

	protected abstract int Index { get; }

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override bool PreAI(Projectile projectile)
	{
		if (LoadGlobals.On(Index) && LoadGlobals.Tuning.TryGetValue(projectile.type, out float rate))
			seen = rate;
		return true;
	}

	public override void AI(Projectile projectile)
	{
		if (LoadGlobals.On(Index) && projectile.velocity.HasNaNs())
			projectile.velocity = Vector2.Zero;
	}
}

/// <summary>Custom hit rules. CanHitNPC runs once for every hit check.</summary>
public abstract class HitRulesProjectile : GlobalProjectile
{
	protected abstract int Index { get; }

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override bool? CanHitNPC(Projectile projectile, NPC target)
	{
		if (LoadGlobals.On(Index) && projectile.trap && target.townNPC && projectile.npcProj)
			return false;
		return null;
	}

	public override bool? CanDamage(Projectile projectile)
	{
		if (LoadGlobals.On(Index) && projectile.damage < 0)
			return false;
		return null;
	}
}

/// <summary>Recolors and overlays on projectiles.</summary>
public abstract class VisualProjectile : GlobalProjectile
{
	protected abstract int Index { get; }

	public override bool IsLoadingEnabled(Mod mod) => Settings.RegisterGlobals;

	public override bool PreDraw(Projectile projectile, ref Color lightColor)
	{
		if (LoadGlobals.On(Index) && LoadGlobals.Tuning.ContainsKey(projectile.type) && projectile.hide)
			lightColor = Color.White;
		return true;
	}

	public override Color? GetAlpha(Projectile projectile, Color lightColor) => null;
}

public sealed class LoadNpc00 : StatusNpc { protected override int Index => 0; }
public sealed class LoadNpc01 : BehaviorNpc { protected override int Index => 1; }
public sealed class LoadNpc02 : HitRulesNpc { protected override int Index => 2; }
public sealed class LoadNpc03 : VisualNpc { protected override int Index => 3; }
public sealed class LoadNpc04 : StatusNpc { protected override int Index => 4; }
public sealed class LoadNpc05 : BehaviorNpc { protected override int Index => 5; }
public sealed class LoadNpc06 : HitRulesNpc { protected override int Index => 6; }
public sealed class LoadNpc07 : VisualNpc { protected override int Index => 7; }
public sealed class LoadNpc08 : StatusNpc { protected override int Index => 8; }
public sealed class LoadNpc09 : BehaviorNpc { protected override int Index => 9; }
public sealed class LoadNpc10 : HitRulesNpc { protected override int Index => 10; }
public sealed class LoadNpc11 : VisualNpc { protected override int Index => 11; }
public sealed class LoadNpc12 : StatusNpc { protected override int Index => 12; }
public sealed class LoadNpc13 : BehaviorNpc { protected override int Index => 13; }
public sealed class LoadNpc14 : HitRulesNpc { protected override int Index => 14; }
public sealed class LoadNpc15 : VisualNpc { protected override int Index => 15; }

public sealed class LoadProjectile00 : StatusProjectile { protected override int Index => 0; }
public sealed class LoadProjectile01 : BehaviorProjectile { protected override int Index => 1; }
public sealed class LoadProjectile02 : HitRulesProjectile { protected override int Index => 2; }
public sealed class LoadProjectile03 : VisualProjectile { protected override int Index => 3; }
public sealed class LoadProjectile04 : StatusProjectile { protected override int Index => 4; }
public sealed class LoadProjectile05 : BehaviorProjectile { protected override int Index => 5; }
public sealed class LoadProjectile06 : HitRulesProjectile { protected override int Index => 6; }
public sealed class LoadProjectile07 : VisualProjectile { protected override int Index => 7; }
public sealed class LoadProjectile08 : StatusProjectile { protected override int Index => 8; }
public sealed class LoadProjectile09 : BehaviorProjectile { protected override int Index => 9; }
public sealed class LoadProjectile10 : HitRulesProjectile { protected override int Index => 10; }
public sealed class LoadProjectile11 : VisualProjectile { protected override int Index => 11; }
public sealed class LoadProjectile12 : StatusProjectile { protected override int Index => 12; }
public sealed class LoadProjectile13 : BehaviorProjectile { protected override int Index => 13; }
public sealed class LoadProjectile14 : HitRulesProjectile { protected override int Index => 14; }
public sealed class LoadProjectile15 : VisualProjectile { protected override int Index => 15; }
