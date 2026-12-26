using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Hjson;
using ZenithFocus.Guard;

namespace GuardTests;

/// <summary>A missing text would show up in the game as a raw key.</summary>
static class TextTests
{
    public static void Both_languages_have_the_same_keys_and_placeholders()
    {
        var chinese = Load("zh-Hans");
        var english = Load("en-US");
        Check.Equal("", string.Join(", ", chinese.Keys.Except(english.Keys).Concat(english.Keys.Except(chinese.Keys))), "keys in one language only");
        foreach (string key in chinese.Keys)
        {
            for (int i = 0; i < 6; i++)
                Check.Equal(english[key].Contains($"{{{i}}}"), chinese[key].Contains($"{{{i}}}"), $"{key} placeholder {i}");
        }
    }

    public static void Every_state_and_reason_has_a_text()
    {
        var texts = Load("en-US");
        foreach (var state in Enum.GetNames<PatchState>())
            Check.True(texts.ContainsKey("States." + state), "States." + state);
        foreach (var reason in Enum.GetNames<PatchReason>().Where(name => name != nameof(PatchReason.None)))
            Check.True(texts.ContainsKey("Reasons." + reason), "Reasons." + reason);
    }

    static Dictionary<string, string> Load(string culture)
    {
        var texts = new Dictionary<string, string>();
        string path = Path.Combine(AppContext.BaseDirectory, "Localization", culture + "_Mods.ZenithFocus.hjson");
        Flatten("", HjsonValue.Load(path).Qo());
        return texts;

        void Flatten(string prefix, JsonObject node)
        {
            foreach (var (key, value) in node)
            {
                if (value.JsonType == JsonType.Object)
                    Flatten(prefix + key + ".", value.Qo());
                else
                    texts.Add(prefix + key, value.Qs());
            }
        }
    }
}
