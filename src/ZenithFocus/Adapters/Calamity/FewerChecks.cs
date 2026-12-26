using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using ZenithFocus.Adapters.V144;
using ZenithFocus.Guard;
using Terraria;
using Terraria.ModLoader;

namespace ZenithFocus.Adapters.Calamity;

/// <summary>
/// Two mods look something up about the player in every update that nobody needs that often during a fight: which music fits
/// the place, and which quests are done. While <see cref="FightFirst"/> says so, each does it in
/// every sixth update only, and each in another one.
/// </summary>
/// <remarks>
/// Neither counts updates. Both write down how things are now, so the result is the same, up to five updates later.
/// <para>Some quests only look when the game's counter is a multiple of 60, which every sixth update still hits. Three
/// others look once in 60 updates at a number of their own, and that update always runs as well. Quests that other mods add
/// can do anything, so with one that nobody has read, all quests stay as they are.</para>
/// </remarks>
[NoJIT]
internal static class FewerChecks
{
    public const string MusicId = FightFirst.Id + "-music", QuestsId = FightFirst.Id + "-quests";

    // UnCalamityModMusic, CalamityOverhaul and CalamityEntropy, versions of 2026-12-26
    const string MusicIl = "39EE19D9900F526FFF5E1037FE6FB44B";
    const string PostUpdateIl = "78835EC2EE87CFD56CB376856C20310C";
    const string QuestsIl = "FABBAD586BE9E6816A0850CD4575C914";
    const string TallyIl = "AA7D71FB88AAADE38943FD54CEDA2656";
    const string EntropyQuestsIl = "BD0ED25679209189F1FED06FAE1C4281";

    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    sealed class Check
    {
        public volatile bool Active;
        public long Skipped;
        public Patch Patch;
    }

    /// <summary>What the quests of CalamityOverhaul need.</summary>
    sealed class QuestRules
    {
        public Func<ICollection> All;
        public Type Milestone, External;

        /// <summary>Of a quest from another mod: what decides whether it is done.</summary>
        public Func<object, Delegate[]> Predicates;

        /// <summary>For how many quests the rest was worked out.</summary>
        public int Known = -1;

        /// <summary>Added to the counter of the game: a quest looks when that is a multiple of 60.</summary>
        public uint[] Phases = [];
    }

    static Check _music, _quests;
    static QuestRules _rules;
    static PatchManager _guard;

    public static (long Music, long Quests) Counts => (_music?.Skipped ?? 0, _quests?.Skipped ?? 0);

    /// <summary>One patch for each mod that is loaded. Not before Mod.Load, see <see cref="IdleOutline"/>.</summary>
    /// <param name="codeOf">The code of a loaded mod, or null.</param>
    /// <param name="typesOf">All classes of a mod that can be loaded.</param>
    public static IEnumerable<Patch> Create(PatchManager guard, Func<string, Assembly> codeOf, Func<Assembly, IEnumerable<Type>> typesOf)
    {
        _guard = guard;
        if (codeOf("UnCalamityModMusic") is { } music)
            yield return Create(_music = new Check(), MusicId, music.GetType("UnCalamityModMusic.Common.MusicFlags"), "PreUpdate", nameof(MusicCanWait), MusicIl);
        if (codeOf("CalamityOverhaul") is { } overhaul)
        {
            _rules = FindRules(overhaul);
            yield return Create(_quests = new Check(), QuestsId, _rules == null ? null : overhaul.GetType("CalamityOverhaul.Content.QuestLogs.QLPlayer"), "PostUpdate", nameof(QuestsCanWait), PostUpdateIl,
                _rules == null ? [] : [new Dependency(new MethodSpec(_rules.Milestone, "ShouldTallyThisFrame", false, typeof(bool)), TallyIl), .. WatchQuests(typesOf(overhaul))]);
        }
    }

    static Patch Create(Check check, string id, Type owner, string method, string question, string fingerprint, params Dependency[] dependencies)
    {
        // A class without this method makes the guard say that it is missing.
        owner ??= typeof(FewerChecks);
        return check.Patch = new Patch(id, [], active => check.Active = active)
        {
            Switch = FightFirst.Id,
            MoreEdits = [new Shortcut(new MethodSpec(owner, method, false, typeof(void)), Shortcut.Part.Return, 0, typeof(FewerChecks).GetMethod(question, Any).MakeGenericMethod(owner), fingerprint)],
            Dependencies = dependencies,
        };
    }

    static QuestRules FindRules(Assembly overhaul)
    {
        var quest = overhaul.GetType("CalamityOverhaul.Content.QuestLogs.Core.QuestNode");
        var external = overhaul.GetType("CalamityOverhaul.Content.QuestLogs.Core.ExternalQuestNode");
        var milestone = overhaul.GetType("CalamityOverhaul.Content.QuestLogs.QLNodes.MilestoneQuest");
        var all = quest?.GetField("_quests", Any);
        var yes = external?.GetField("_completeBool", Any);
        var share = external?.GetField("_completeFloat", Any);
        if (milestone == null || all?.IsStatic != true || !typeof(IDictionary).IsAssignableFrom(all.FieldType) || yes?.FieldType != typeof(Func<Player, bool>) || share?.FieldType != typeof(Func<Player, float>))
            return null;
        var one = Expression.Parameter(typeof(object));
        var node = Expression.Convert(one, external);
        return new QuestRules
        {
            All = Expression.Lambda<Func<ICollection>>(Expression.Property(Expression.Convert(Expression.Field(null, all), typeof(IDictionary)), nameof(IDictionary.Values))).Compile(),
            Milestone = milestone,
            External = external,
            Predicates = Expression.Lambda<Func<object, Delegate[]>>(Expression.NewArrayInit(typeof(Delegate), Expression.Field(node, yes), Expression.Field(node, share)), one).Compile(),
        };
    }

    /// <summary>What each quest of CalamityOverhaul does. A hook of another mod on one of them would run less often as well.</summary>
    static Dependency[] WatchQuests(IEnumerable<Type> types)
    {
        var methods = QuestMethods(types);
        bool known = SkippedCode.Fingerprint(methods) == QuestsIl;
        return [.. methods.Select(method => new Dependency(MethodSpec.Of(method), known ? IlFingerprint.Compute(method) : QuestsIl))];
    }

    internal static MethodInfo[] QuestMethods(IEnumerable<Type> types)
    {
        const BindingFlags Own = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return [.. types.Where(IsQuest).Select(type => type.GetMethod("UpdateByPlayer", Own, [])).Where(method => method != null)];

        static bool IsQuest(Type type)
        {
            while (type != null && type.FullName != "CalamityOverhaul.Content.QuestLogs.Core.QuestNode")
                type = type.BaseType;
            return type != null;
        }
    }

    public static void Clear()
    {
        _music = _quests = null;
        _rules = null;
        _guard = null;
    }

    // ---- The hooks ----

    static bool MusicCanWait<T>(T part) => CanWait(_music, 2);

    static bool QuestsCanWait<T>(T part) => CanWait(_quests, 0);

    static bool CanWait(Check check, uint turn)
    {
        if (!Program.IsMainThread)
            _guard.KeepHooks(check.Patch);
        if (!check.Active || !FightFirst.MayWait(turn) || check == _quests && !NoQuestLooksNow())
            return false;
        check.Skipped++;
        FightFirst.CountSkip();
        return true;
    }

    static bool NoQuestLooksNow()
    {
        try
        {
            var rules = _rules;
            var all = rules.All();
            if (all.Count != rules.Known)
            {
                if (UnknownQuest(all) is { } mod)
                {
                    _guard.TurnOff(_quests.Patch, PatchReason.UncheckedModVersion, mod);
                    return false;
                }
                rules.Phases = [.. all.Cast<object>().Where(rules.Milestone.IsInstanceOfType).Select(PhaseOf)];
                rules.Known = all.Count;
            }
            foreach (uint phase in rules.Phases)
            {
                if ((Main.GameUpdateCount + phase) % 60 == 0)
                    return false;
            }
            return true;
        }
        catch (Exception e)
        {
            // Nothing has happened yet, so the quests can still look.
            _guard.ReportException(_quests.Patch, e);
            return false;
        }
    }

    /// <summary>As the quest works it out when it first looks, which for a locked one is still to come. It differs every time the game starts.</summary>
    static uint PhaseOf(object quest) => (uint)(Math.Abs(quest.GetType().Name.GetHashCode()) % 60);

    /// <summary>The mod with a quest that nobody has read, or null.</summary>
    static string UnknownQuest(ICollection all)
    {
        var known = new Dictionary<Type, bool>();
        foreach (var method in all.Cast<object>().Where(_rules.External.IsInstanceOfType).SelectMany(quest => _rules.Predicates(quest)).Where(predicate => predicate != null).Select(predicate => predicate.Method))
        {
            var owner = method.DeclaringType;
            while (owner?.DeclaringType != null)
                owner = owner.DeclaringType;
            if (owner == null)
                return "unknown";
            if (!known.TryGetValue(owner, out bool read))
                known[owner] = read = owner.FullName == "CalamityEntropy.CWRQuestSupport" && SkippedCode.Fingerprint(CodeIn(owner)) == EntropyQuestsIl;
            if (!read)
                return owner.Assembly.GetName().Name;
        }
        return null;
    }

    /// <summary>All methods of a class and of the classes in it.</summary>
    internal static IEnumerable<MethodBase> CodeIn(Type type) =>
        type.GetMethods(Any | BindingFlags.DeclaredOnly).Where(method => method.GetMethodBody() != null).Concat(type.GetNestedTypes(Any).SelectMany(CodeIn));
}
