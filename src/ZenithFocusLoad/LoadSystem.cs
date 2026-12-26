using Terraria.ModLoader;

namespace ZenithFocusLoad;

public sealed class LoadSystem : ModSystem
{
	public override void PostSetupContent() => EventLog.FindParticles();

	public override void PreUpdateEntities() => Session.Tick();

	// No time means no day/night events; no event updates means no rain, sandstorm or slime rain rolls.
	public override void ModifyTimeRate(ref double timeRate, ref double tileUpdateRate, ref double eventUpdateRate)
	{
		if (Session.Active)
			timeRate = eventUpdateRate = 0;
	}

	public override void PostUpdateTime() => Session.HoldSky();

	public override void PreUpdateNPCs()
	{
		Session.HoldSky();
		// Can end the session.
		BossRun.Update();
		if (Session.Active)
			Spawner.FillNpcs();
	}

	public override void PostUpdateNPCs()
	{
		BossRun.HoldLife();
		if (Session.Active)
			AllocLoad.Run(Knobs.Get(Knob.Alloc));
	}

	public override void PreUpdateProjectiles()
	{
		if (!Session.Active)
			return;
		Spawner.MarkHittable();
		Spawner.FillProjectiles();
	}

	public override void PostUpdateProjectiles()
	{
		BossRun.HoldLife();
	}

	public override void PreUpdateDusts()
	{
		if (!Session.Active)
			return;
		Spawner.FillDust();
		Spawner.FillGore();
	}

	public override void PostUpdateEverything()
	{
		Session.HoldSky();
		if (Session.Active)
			Camera.Step();
		Swing.EndUpdate();
		EventLog.Commit();
	}

	public override void ModifyScreenPosition() => Camera.Apply();

	public override void PostDrawTiles() => DrawLoad.EndWindow();

	public override void OnWorldUnload() => Session.Stop();

	public override void ClearWorld()
	{
		Session.Forget();
		BossRun.Notice = null;
	}
}
