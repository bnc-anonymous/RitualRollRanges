using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.Shared;
using ExileCore2.Shared.Enums;

namespace RitualRolls;

/// <summary>One ranged value on a mod: what it rolled, out of what.</summary>
internal readonly record struct RolledValue(int Value, int Low, int High)
{
    /// <summary>0 at the bottom of the range, 1 at the top.</summary>
    public float Quality => Math.Clamp((Value - Low) / (float)(High - Low), 0f, 1f);
}

/// <summary>One mod that has a range, reduced to how good its roll is.</summary>
internal sealed class RolledMod
{
    public string ModId = "";
    public string Text = "";

    /// <summary>Only the values that have a spread, in the mod's own order.</summary>
    public List<RolledValue> Values = new List<RolledValue>();

    /// <summary>0 = worst possible roll, 1 = perfect. Averaged over the mod's ranged values.</summary>
    public float Quality;

    /// <summary>"17 of 10-20", per ranged value, for the settings panel.</summary>
    public string Detail = "";
}

/// <summary>A unique in the ritual window, as plain data. Read once per window change.</summary>
internal sealed class RitualItem
{
    public NormalInventoryItem Element;
    public string UniqueName = "";
    public List<RolledMod> Mods = new List<RolledMod>();
}

internal enum Tier
{
    None,
    NearPerfect,
    Perfect,
}

internal sealed class Verdict
{
    public RitualItem Item;
    public Tier Tier;

    /// <summary>Average of every ranged roll on the item, the right way up.</summary>
    public float Average;

    public string Reason = "";
}

internal static class RitualReader
{
    /// <summary>
    /// Reads the uniques out of the ritual window's items. Everything is copied into plain data
    /// here, once, so evaluating and drawing never touch game memory for mods again.
    /// </summary>
    public static List<RitualItem> Read(IList<NormalInventoryItem> elements, bool includeImplicits)
    {
        var items = new List<RitualItem>();
        if (elements == null)
            return items;

        foreach (var element in elements)
        {
            var item = ReadOne(element, includeImplicits);
            if (item != null)
                items.Add(item);
        }

        return items;
    }

    private static RitualItem ReadOne(NormalInventoryItem element, bool includeImplicits)
    {
        var entity = Safe.Read(() => element?.Item, null);
        var mods = Safe.Read(() => entity?.GetComponent<Mods>(), null);
        if (mods == null)
            return null;

        if (Safe.Read(() => mods.ItemRarity, ItemRarity.Unknown) != ItemRarity.Unique)
            return null;

        // Unidentified uniques have no rolled values to judge.
        if (!Safe.Read(() => mods.Identified, false))
            return null;

        var item = new RitualItem
        {
            Element = element,
            UniqueName = (Safe.Read(() => mods.UniqueName, "") ?? "").Trim(),
        };

        if (item.UniqueName.Length == 0)
            item.UniqueName = "(unnamed unique)";

        // ItemMods is the list ItemFilterLibrary - and so every other plugin - reads.
        var all = Safe.Read(() => mods.ItemMods, null);
        var source = all is { Count: > 0 }
            ? includeImplicits ? all : WithoutImplicits(all, Safe.Read(() => mods.ImplicitMods, null))
            : ReadRawMods(mods, includeImplicits);
        AddRangedMods(source, item.Mods);

        return item;
    }

    private const int MaxRawMods = 64;

    /// <summary>
    /// ExileCore2 returns empty mod lists for an item with a lot of mods - Erian's Cobble, with 15,
    /// was the first seen - although the records are all there. This reads them straight from the
    /// component's arrays instead. Only used when ItemMods comes back empty.
    /// </summary>
    public static List<ItemMod> ReadRawMods(Mods mods, bool includeImplicits)
    {
        var raw = Safe.Read(() => (GameOffsets2.ModsComponentOffsets?)mods.ModsStruct, null);
        if (raw is not { } offsets)
            return null;

        var list = new List<ItemMod>();
        if (includeImplicits)
            AddRawMods(mods, offsets.implicitMods, list);

        AddRawMods(mods, offsets.explicitMods, list);
        return list;
    }

    private static void AddRawMods(Mods mods, GameOffsets2.Native.NativePtrArray array, List<ItemMod> into)
    {
        var size = ItemMod.STRUCT_SIZE;
        if (size <= 0 || array.First == 0 || array.Size <= 0 || array.Size % size != 0 || array.Size / size > MaxRawMods)
            return;

        for (var i = 0; i < array.Size / size; i++)
        {
            var address = array.First + i * size;
            var mod = Safe.Read(() => mods.GetObject<ItemMod>(address), null);

            // A record with no mod behind it means the stride or the array is wrong; stop rather
            // than read on into garbage.
            if (string.IsNullOrEmpty(Safe.Read(() => mod?.ModRecord?.Key, null)))
                return;

            into.Add(mod);
        }
    }

    /// <summary>
    /// ItemMods includes implicits, and the only way to take them out is the ImplicitMods
    /// sub-list. Sub-list offsets are the first thing to go stale in this client, so it is only
    /// trusted when every entry in it is also in ItemMods. If not, nothing is removed: judging an
    /// implicit by mistake is a far smaller error than judging mods that are not there.
    /// </summary>
    private static List<ItemMod> WithoutImplicits(List<ItemMod> all, List<ItemMod> implicits)
    {
        if (all == null)
            return null;

        if (implicits is not { Count: > 0 })
            return all;

        var remaining = all.ToList();
        foreach (var implicitMod in implicits)
        {
            var key = MatchKey(implicitMod);
            var index = remaining.FindIndex(m => MatchKey(m) == key);
            if (index < 0)
                return all;

            remaining.RemoveAt(index);
        }

        return remaining;
    }

    private static string MatchKey(ItemMod mod)
    {
        var values = Safe.Read(() => mod?.Values, null);
        return $"{Safe.Read(() => mod?.Name, "")}|{(values == null ? "" : string.Join(",", values))}";
    }

    private static void AddRangedMods(List<ItemMod> source, List<RolledMod> into)
    {
        if (source == null)
            return;

        foreach (var mod in source)
        {
            var rolled = ReadRangedMod(mod);
            if (rolled == null)
                continue;

            // Guard against the same mod being listed twice, which would double its weight.
            if (into.Any(x => x.ModId == rolled.ModId && x.Detail == rolled.Detail))
                continue;

            into.Add(rolled);
        }
    }

    private static RolledMod ReadRangedMod(ItemMod mod)
    {
        if (mod == null)
            return null;

        var values = Safe.Read(() => mod.Values, null);
        if (values is not { Count: > 0 })
            return null;

        var ranges = Safe.Read(() => mod.ValuesMinMax, null);
        if (ranges is not { Length: > 0 })
            ranges = Safe.Read(() => mod.ModRecord?.StatRange, null);

        if (ranges is not { Length: > 0 })
            return null;

        var rolled = new List<RolledValue>();
        for (var i = 0; i < values.Count && i < ranges.Length; i++)
        {
            var range = ranges[i];
            if (range == null)
                continue;

            var low = Math.Min(range.Min, range.Max);
            var high = Math.Max(range.Min, range.Max);

            // A value with no spread cannot roll well or badly, so it is not a roll at all.
            if (high != low)
                rolled.Add(new RolledValue(values[i], low, high));
        }

        if (rolled.Count == 0)
            return null;

        return new RolledMod
        {
            ModId = ModIdentity(mod),
            Text = ModText(mod),
            Values = rolled,
            Quality = rolled.Average(v => v.Quality),
            Detail = string.Join(", ", rolled.Select(v => $"{v.Value} of {v.Low}-{v.High}")),
        };
    }

    private static string ModIdentity(ItemMod mod)
    {
        var raw = Safe.Read(() => mod.RawName, "");
        if (!string.IsNullOrWhiteSpace(raw))
            return raw;

        var key = Safe.Read(() => mod.ModRecord?.Key, "");
        if (!string.IsNullOrWhiteSpace(key))
            return key;

        return Safe.Read(() => mod.Name, "") ?? "";
    }

    /// <summary>
    /// Labels a mod by the stat ids in the game's own mods.dat, read live from memory, rather
    /// than by ItemMod.Translation.
    ///
    /// Translation goes through the HUD's bundled stat_descriptions.json, which is keyed by
    /// numeric stat index and goes stale when the game adds or renumbers stats. On Arakaali's
    /// Gift that gave one "&lt;unknown ...&gt;" and, on a charm stat, a map mod's text ("Area has
    /// 16% increased chance to contain Essences"). A stat id is less pretty, but it is never
    /// another mod's description.
    /// </summary>
    private static string ModText(ItemMod mod)
    {
        var stats = Safe.Read(() => mod.ModRecord?.StatNames, null);
        if (stats is { Length: > 0 })
        {
            var names = new List<string>();
            foreach (var stat in stats)
            {
                var name = Humanise(Safe.Read(() => stat?.Key, ""));
                if (name.Length > 0 && !names.Contains(name))
                    names.Add(name);
            }

            if (names.Count > 0)
                return string.Join(" / ", names);
        }

        foreach (var candidate in new Func<string>[] { () => mod.DisplayName, () => mod.Name })
        {
            var text = CleanText(Safe.Read(candidate, ""));
            if (text.Length > 0)
                return text;
        }

        return ModIdentity(mod);
    }

    /// <summary>"charm_recover_life_equal_to_x%_of_mana_flask" reads better with spaces.</summary>
    private static string Humanise(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "";

        return Regex.Replace(key.Replace('_', ' '), @"\s{2,}", " ").Trim();
    }

    private static readonly Regex LinkedWord = new Regex(@"\[([^\]|]*)\|([^\]]*)\]", RegexOptions.Compiled);
    private static readonly Regex BareWord = new Regex(@"\[([^\]|]*)\]", RegexOptions.Compiled);
    private static readonly Regex StyledText = new Regex(@"<[^>]*>\{([^}]*)\}", RegexOptions.Compiled);

    /// <summary>
    /// Game text carries markup: "[Internal|Display]" links, bare "[Word]" links and
    /// "&lt;style&gt;{text}" runs. Keep what a tooltip would show.
    /// </summary>
    public static string CleanText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        text = LinkedWord.Replace(text, m => m.Groups[2].Value);
        text = BareWord.Replace(text, m => m.Groups[1].Value);
        text = StyledText.Replace(text, m => m.Groups[1].Value);
        return Regex.Replace(text.Replace('\n', ' ').Replace('\r', ' '), @"\s{2,}", " ").Trim();
    }
}

internal static class RollEvaluator
{
    private const float PerfectQuality = 0.9999f;

    public static List<Verdict> Evaluate(List<RitualItem> items, RitualRollsSettings settings, RuleSet rules)
    {
        var verdicts = new List<Verdict>(items.Count);
        foreach (var item in items)
            verdicts.Add(Evaluate(item, settings, rules));

        return verdicts;
    }

    private static Verdict Evaluate(RitualItem item, RitualRollsSettings settings, RuleSet rules)
    {
        // The user's own rule if they have one, else the shipped one - and only if it is enabled.
        var rule = rules.Effective(item.UniqueName);
        if (rule is { Enabled: false })
            rule = null;

        var verdict = Judge(item, settings, rules, rule);

        // An overall figure for the settings panel. Oriented, so a "lower is better" mod rolling
        // low pulls the average up rather than down.
        verdict.Average = AverageQuality(item, rule);
        return verdict;
    }

    private static Verdict Judge(RitualItem item, RitualRollsSettings settings, RuleSet rules, UniqueRule rule)
    {
        if (rules.IsIgnored(item.UniqueName))
            return None(item, "ignored");

        if (item.Mods.Count == 0)
            return None(item, "no ranged mods");

        if (rule != null && TryEvaluateRule(item, rule, out var ruled))
            return ruled;

        return EvaluateGlobal(item, settings, rule);
    }

    /// <summary>
    /// Every value with a threshold must meet it, in its own units. Returns false when nothing in
    /// the rule constrains this item, so the global setting takes over instead of the rule
    /// silently highlighting nothing.
    /// </summary>
    private static bool TryEvaluateRule(RitualItem item, UniqueRule rule, out Verdict verdict)
    {
        verdict = null;
        var considered = new List<(bool Passes, float Quality)>();

        foreach (var modRule in rule.Mods)
        {
            var rolled = item.Mods.FirstOrDefault(m => m.ModId == modRule.ModId);
            if (rolled == null)
                continue;

            for (var i = 0; i < modRule.Values.Count && i < rolled.Values.Count; i++)
            {
                var valueRule = modRule.Values[i];
                if (modRule.IsIgnored(valueRule))
                    continue;

                var value = rolled.Values[i];
                var passes = modRule.Maximum ? value.Value <= valueRule.Threshold : value.Value >= valueRule.Threshold;
                considered.Add((passes, modRule.Maximum ? 1f - value.Quality : value.Quality));
            }
        }

        if (considered.Count == 0)
            return false;

        if (considered.Any(c => !c.Passes))
        {
            verdict = None(item, "rule not met");
            return true;
        }

        verdict = new Verdict
        {
            Item = item,
            Tier = considered.All(c => c.Quality >= PerfectQuality) ? Tier.Perfect : Tier.NearPerfect,
            Reason = "unique rule",
        };
        return true;
    }

    /// <summary>
    /// How good a mod's roll is, the right way up. A mod the unique's rule marks as "maximum" is a
    /// drawback, so rolling low is rolling well - and that holds for the global rule too.
    /// </summary>
    private static float Oriented(RolledMod mod, UniqueRule rule)
    {
        var inverted = rule?.Mods.Any(m => m.Maximum && m.ModId == mod.ModId) == true;
        return inverted ? 1f - mod.Quality : mod.Quality;
    }

    /// <summary>
    /// The item's average roll against the threshold - the same average that is drawn on the item,
    /// so the number the player sees is exactly the number being compared. (Judging every roll
    /// while displaying the average meant a 71% item needed a 40% threshold to highlight.)
    /// Demanding that particular mods be high is what a per-unique rule is for.
    /// </summary>
    private static Verdict EvaluateGlobal(RitualItem item, RitualRollsSettings settings, UniqueRule rule)
    {
        var average = AverageQuality(item, rule);
        if (AsPercent(average) < settings.Threshold.Value)
            return None(item, "average below threshold");

        return new Verdict
        {
            Item = item,
            // An average of 100% can only come from every roll being perfect.
            Tier = average >= PerfectQuality ? Tier.Perfect : Tier.NearPerfect,
            Reason = "average",
        };
    }

    /// <summary>The one definition of an item's average roll, used both to judge and to display.</summary>
    private static float AverageQuality(RitualItem item, UniqueRule rule) =>
        item.Mods.Count == 0 ? 0f : item.Mods.Average(m => Oriented(m, rule));

    /// <summary>
    /// Floored, never rounded: a 99.6% roll must not read as 100 and claim to be perfect.
    /// </summary>
    public static int AsPercent(float quality) => (int)Math.Floor(quality * 100f + 0.0001f);

    public static bool SameName(string a, string b) =>
        string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);

    private static Verdict None(RitualItem item, string reason) =>
        new Verdict { Item = item, Tier = Tier.None, Reason = reason };
}

internal static class Safe
{
    /// <summary>Remote memory reads throw at arbitrary moments; never let one reach Render.</summary>
    public static T Read<T>(Func<T> getter, T fallback)
    {
        try
        {
            return getter();
        }
        catch
        {
            return fallback;
        }
    }
}
