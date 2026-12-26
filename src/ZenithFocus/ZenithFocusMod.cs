using System.Linq;
using System.Reflection;
using ZenithFocus.Adapters.Calamity;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Config;
using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria.ModLoader;
using Terraria.ModLoader.Core;

namespace ZenithFocus;

public sealed class ZenithFocusMod : Mod
{
    internal PatchManager Guard { get; }

    internal ModCallApi Api { get; }

    // Everything exists from the constructor on, because mods that load before us may already use Mod.Call.
    public ZenithFocusMod()
    {
        Guard = new PatchManager(LogInfo, LogWarning, () => HookMoment.IsSafe);
        Guard.Register(NullProbe.Create(Guard));
        var hitFilter = HitFilter.Create(Guard, LogInfo);
        Guard.Register(HitJump.Create(Guard, hitFilter));
        Guard.Register(hitFilter);
        Guard.Register(SectionPatch.Create(Guard));
        Guard.Register(LaterGrowth.Create(Guard));
        Api = new ModCallApi(Guard, LogInfo, LogWarning);
    }

    public override void Load()
    {
        if (OptInTest.Create(CodeOf) is { } optInTest)
            Guard.Register(optInTest);
        if (IdleOutline.Create(Guard, CodeOf) is { } idleOutline)
            Guard.Register(idleOutline);
        if (ArenaCull.Create(Guard, CodeOf) is { } arenaCull)
            Guard.Register(arenaCull);
        if (ShadowScan.Create(Guard, CodeOf) is { } shadowScan)
            Guard.Register(shadowScan);
        if (MusicScan.Create(Guard, CodeOf, ModLoader.Mods.SelectMany(mod => AssemblyManager.GetLoadableTypes(mod.Code))) is { } musicScan)
            Guard.Register(musicScan);
        if (LumenylScan.Create(Guard, CodeOf) is { } lumenylScan)
            Guard.Register(lumenylScan);
        if (HiddenPlayer.Create(Guard, CodeOf) is { } hiddenPlayer)
            Guard.Register(hiddenPlayer);
        if (HiddenPlayerHunt.Create(Guard, CodeOf) is { } hiddenPlayerHunt)
            Guard.Register(hiddenPlayerHunt);
        if (TypeFirst.CreateGoozma(Guard, CodeOf) is { } goozmaCheck)
            Guard.Register(goozmaCheck);
        if (TypeFirst.CreateOldDuke(Guard, CodeOf, AssemblyManager.GetLoadableTypes) is { } oldDukeCheck)
            Guard.Register(oldDukeCheck);
        if (LookupOnce.CreateBoss(Guard, CodeOf) is { } bossNumbers)
            Guard.Register(bossNumbers);
        if (LookupOnce.CreateIcon(Guard, CodeOf) is { } mapIcons)
            Guard.Register(mapIcons);
        if (DashCooldowns.Create(Guard, CodeOf) is { } dashCooldowns)
            Guard.Register(dashCooldowns);
        if (ColosseumCheck.Create(Guard, CodeOf) is { } colosseumCheck)
            Guard.Register(colosseumCheck);
        if (EntropyShots.Create(Guard, CodeOf) is { } entropyShots)
            Guard.Register(entropyShots);
        if (SegmentSprites.Create(Guard, CodeOf, ModLoader.Mods.SelectMany(mod => AssemblyManager.GetLoadableTypes(mod.Code)), ModContent.GetContent<GlobalNPC>) is { } segmentSprites)
            Guard.Register(segmentSprites);
        if (ClearRain.Create(Guard, CodeOf) is { } clearRain)
            Guard.Register(clearRain);
        if (NoBuffs.Create(Guard, CodeOf) is { } noBuffs)
            Guard.Register(noBuffs);
        if (LaterGrowth.CreateCalamity(Guard, CodeOf) is { } laterGrowth)
            Guard.Register(laterGrowth);
        foreach (var fewerChecks in FewerChecks.Create(Guard, CodeOf, AssemblyManager.GetLoadableTypes))
            Guard.Register(fewerChecks);
        var config = ModContent.GetInstance<ZenithFocusConfig>();
        Guard.ApplySettings(config.IsEnabled);
        // This is the loading thread. The main thread draws the menu meanwhile, which runs one of the methods we hook.
        HookMoment.OnMainThread(() => Guard.Install(new InstallOptions(config.SafeMode, config.AllowUnverifiedVersions, ModLoader.HasMod)));
    }

    public override void Unload()
    {
        Guard.Dispose();
        NullProbe.Clear();
        HitFilter.Clear();
        HitJump.Clear();
        IdleOutline.Clear();
        ArenaCull.Clear();
        ShadowScan.Clear();
        MusicScan.Clear();
        LumenylScan.Clear();
        HiddenPlayer.Clear();
        HiddenPlayerHunt.Clear();
        TypeFirst.Clear();
        LookupOnce.Clear();
        DashCooldowns.Clear();
        ColosseumCheck.Clear();
        EntropyShots.Clear();
        SegmentSprites.Clear();
        ClearRain.Clear();
        NoBuffs.Clear();
        FewerChecks.Clear();
        LaterGrowth.Clear();
        FightFirst.Forget();
        SectionSpread.Reset();
    }

    public override object Call(params object[] args) =>
        Api.Handle(args?.Select(arg => arg is Mod mod ? mod.Name : arg).ToArray());

    static Assembly CodeOf(string mod) => ModLoader.TryGetMod(mod, out var found) ? found.Code : null;

    void LogInfo(string message) => Logger.Info(message);

    void LogWarning(string message) => Logger.Warn(message);
}
