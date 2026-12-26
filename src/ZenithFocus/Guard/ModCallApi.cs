using System;
using System.Collections.Generic;

namespace ZenithFocus.Guard;

/// <summary>
/// The Mod.Call interface. Message names and feature ids are a contract with other mods. Bad input is logged and
/// answered with false; it never throws into the calling mod.
/// </summary>
public sealed class ModCallApi(PatchManager guard, Action<string> info, Action<string> warn)
{
    public const int Version = 1;

    readonly HashSet<(string Kind, int AiStyle)> _excludedAiStyles = [];

    public int ExcludedAiStyleCount
    {
        get
        {
            lock (_excludedAiStyles)
                return _excludedAiStyles.Count;
        }
    }

    public object Handle(object[] args) => args switch
    {
        ["GetApiVersion", ..] => Version,
        // Only the id is required: a request to turn something off should not fail over a missing reason.
        ["DisableFeature", string id, ..] => guard.Block(id, $"{TextAt(args, 3)}: {TextAt(args, 2)}") || UnknownFeature(id),
        ["ExcludeAiStyle", ("npc" or "projectile") and string kind, int aiStyle, ..] => Exclude(kind, aiStyle, TextAt(args, 3)),
        ["IsFeatureActive", string id, ..] => guard.GetStatus(id) is { } status ? status.State == PatchState.Active : UnknownFeature(id),
        ["GetFeatureStatus", string id, ..] => guard.GetStatus(id) is { } status ? status.ToString() : UnknownFeatureText(id),
        ["RecheckHooks", ..] => guard.RecheckHooks(),
        _ => Reject(args),
    };

    // No feature in this version looks at AI styles, so "skip this one" already holds. Kept for the status page.
    bool Exclude(string kind, int aiStyle, string by)
    {
        lock (_excludedAiStyles)
            _excludedAiStyles.Add((kind, aiStyle));
        info($"Mod.Call: {by} excluded {kind} aiStyle {aiStyle}.");
        return true;
    }

    bool UnknownFeature(string id)
    {
        warn($"Mod.Call: unknown feature id \"{id}\".");
        return false;
    }

    // Callers cast this answer to string, so it must not be a bool.
    string UnknownFeatureText(string id)
    {
        UnknownFeature(id);
        return "Unknown";
    }

    bool Reject(object[] args)
    {
        warn($"Mod.Call: message or arguments not recognised: \"{TextAt(args, 0)}\".");
        return false;
    }

    static string TextAt(object[] args, int index) =>
        args != null && index < args.Length && args[index] is string text ? text : "unknown";
}
