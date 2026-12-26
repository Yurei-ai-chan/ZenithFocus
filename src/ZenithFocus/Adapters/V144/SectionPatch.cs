using ZenithFocus.Guard;
using ZenithFocus.Sections;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.V144;

/// <summary>
/// Puts <see cref="SectionSpread"/> under the guard. It hooks nothing, but it repeats what these two methods do, so they
/// have to be the ones it was written for.
/// </summary>
// NoJIT: see NullProbe.
[NoJIT]
internal static class SectionPatch
{
    public static Patch Create(PatchManager guard)
    {
        var frame = new MethodSpec(typeof(WorldGen), "SectionTileFrame", true, typeof(void),
            typeof(int), typeof(int), typeof(int), typeof(int));
        var bounds = new MethodSpec(typeof(WorldGen), "GetSectionBounds", true, typeof(void),
            typeof(int), typeof(int), typeof(int), typeof(int),
            typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType(), typeof(int).MakeByRefType());
        var patch = new Patch(SectionSpread.Id, [], SectionSpread.SetActive)
        {
            // tModLoader 1.4.4.9, build 2026.10.3.1
            Dependencies =
            [
                new Dependency(frame, "50538021A49CF31B34A6D35E84F9459D")
                {
                    // Our own measuring tools. They only take the time.
                    AllowedHooks = [ReviewedMethod.OwnTool("ZenithFocusBench", "SectionTileFrame"), ReviewedMethod.OwnTool("ZenithFocusLab", "Time")],
                },
                new Dependency(bounds, "3D23B9634EFCFC0F7D30238914A15631"),
            ],
        };
        SectionSpread.Failed = e => guard.ReportException(patch, e);
        return patch;
    }
}
