using System.Collections.Generic;
using System.Drawing;
using ExileCore2.Shared.Attributes;
using ExileCore2.Shared.Interfaces;
using ExileCore2.Shared.Nodes;

namespace RitualRolls;

public class RitualRollsSettings : ISettings
{
    public ToggleNode Enable { get; set; } = new ToggleNode(false);

    // Everything below Enable is drawn by the plugin's own panel, under grouped headings the
    // attribute menu cannot produce. Property names are the saved-settings keys - rename them and
    // saved values are lost.

    /// <summary>Minimum roll quality, as a % of perfect, for a roll to count as near perfect.</summary>
    [IgnoreMenu]
    public RangeNode<int> Threshold { get; set; } = new RangeNode<int>(90, 0, 100);

    [IgnoreMenu]
    public ToggleNode IncludeImplicits { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public ToggleNode RitualWindow { get; set; } = new ToggleNode(true);

    /// <summary>The Nameless Seer's window: the NPC shop window, read only in Moment of Zen.</summary>
    [IgnoreMenu]
    public ToggleNode NamelessSeer { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public ToggleNode DrawBorders { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public RangeNode<int> BorderThickness { get; set; } = new RangeNode<int>(2, 1, 3);

    [IgnoreMenu]
    public ColorNode PerfectColor { get; set; } = new ColorNode(Palette.Green);

    [IgnoreMenu]
    public ColorNode NearPerfectColor { get; set; } = new ColorNode(Palette.Yellow);

    [IgnoreMenu]
    public ToggleNode ShowPercentForPerfect { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public ToggleNode ShowPercentForNearPerfect { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public ToggleNode ShowPercentForAll { get; set; } = new ToggleNode(false);

    [IgnoreMenu]
    public ToggleNode PercentGradient { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public ColorNode TextColor { get; set; } = new ColorNode(Color.White);

    /// <summary>Hovering any item in the window hides every drawing. Overrides HideHoveredItem.</summary>
    [IgnoreMenu]
    public ToggleNode HideAllOnHover { get; set; } = new ToggleNode(true);

    [IgnoreMenu]
    public ToggleNode HideHoveredItem { get; set; } = new ToggleNode(false);

    [IgnoreMenu]
    public List<string> IgnoredUniques { get; set; } = new List<string>();

    /// <summary>
    /// Shipped ignores this user has turned off. Kept as an explicit "no" so a later update to
    /// rules.json does not ignore them again.
    /// </summary>
    [IgnoreMenu]
    public List<string> UnignoredUniques { get; set; } = new List<string>();

    /// <summary>Saved settings never pick up changed defaults; bumped and migrated on load.</summary>
    [IgnoreMenu]
    public int ConfigVersion { get; set; }

    [IgnoreMenu]
    public List<UniqueRule> UniqueRules { get; set; } = new List<UniqueRule>();
}

/// <summary>
/// Per-unique thresholds, in each roll's own units. A unique with a rule is highlighted when every
/// value with a threshold meets it; a slider left at its permissive end is ignored. If nothing has
/// a threshold, the global setting applies.
/// </summary>
public class UniqueRule
{
    public string Name { get; set; } = "";
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Filled in from the item itself the first time this unique is seen in a window,
    /// so the sliders need no typing and survive a restart.
    /// </summary>
    public List<ModRule> Mods { get; set; } = new List<ModRule>();
}

internal static class Palette
{
    public static readonly Color Green = Color.FromArgb(255, 60, 230, 90);
    public static readonly Color Yellow = Color.FromArgb(255, 255, 215, 40);

    /// <summary>The defaults before perfect and near perfect swapped colours.</summary>
    public static readonly Color OldPerfectGold = Color.FromArgb(255, 255, 200, 40);
    public static readonly Color OldNearPerfectGreen = Green;
}

public class ModRule
{
    /// <summary>The mod's internal id, which is stable across rolls of the same unique.</summary>
    public string ModId { get; set; } = "";

    /// <summary>Display text, as last seen. For the slider label only.</summary>
    public string Text { get; set; } = "";

    /// <summary>
    /// Lower is better for this mod - a drawback such as increased cost. Thresholds become
    /// maximums, and the global rule scores the mod the other way up too.
    /// </summary>
    public bool Maximum { get; set; }

    /// <summary>One entry per ranged value, in the order the mod lists them.</summary>
    public List<ValueRule> Values { get; set; } = new List<ValueRule>();

    /// <summary>Pre-range rules stored a 0-100 percentage; converted on first sight, then 0.</summary>
    public int MinimumPercent { get; set; }

    /// <summary>Still read from old settings, but left out of saved and exported JSON once it is 0.</summary>
    public bool ShouldSerializeMinimumPercent() => MinimumPercent != 0;

    /// <summary>A threshold at the permissive end lets every roll through, so it is no threshold.</summary>
    public bool IsIgnored(ValueRule value) => Maximum ? value.Threshold >= value.High : value.Threshold <= value.Low;
}

public class ValueRule
{
    /// <summary>The roll range, as read from the item.</summary>
    public int Low { get; set; }

    public int High { get; set; }

    /// <summary>In the value's own units: "at least" normally, "at most" when the mod is inverted.</summary>
    public int Threshold { get; set; }
}
