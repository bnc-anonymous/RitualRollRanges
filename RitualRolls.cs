using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using ExileCore2;
using ExileCore2.PoEMemory;
using ExileCore2.PoEMemory.Elements;
using ExileCore2.PoEMemory.Elements.InventoryElements;
using ExileCore2.Shared.Enums;
using ImGuiNET;
using RectangleF = ExileCore2.Shared.RectangleF;
using Vector2 = System.Numerics.Vector2;

namespace RitualRolls;

/// <summary>
/// Borders the uniques in the ritual reward window, and the Nameless Seer's, whose rolls are
/// perfect or close to it.
///
/// Built to cost nothing while the window is shut and almost nothing while it is open: items are
/// read once when the window opens or its contents change, reduced to plain numbers, and judged
/// from those. Drawing touches game memory only for the rectangles of highlighted items.
/// </summary>
public partial class RitualRolls : BaseSettingsPlugin<RitualRollsSettings>
{
    /// <summary>How often to check an open window for changed contents.</summary>
    private const long ScanIntervalMs = 100;

    private static readonly Color PercentBackground = Color.FromArgb(190, 0, 0, 0);

    /// <summary>Space between a border and the edge of its cell, so neighbouring borders never touch.</summary>
    private const int BorderGap = 1;

    private IList<NormalInventoryItem> _elements = new List<NormalInventoryItem>();
    private RuleSet _rules;
    private List<RitualItem> _items = new List<RitualItem>();
    private List<Verdict> _verdicts = new List<Verdict>();
    private long _signature;
    private long _lastScan;
    private bool _windowOpen;
    private WindowKind _windowKind;
    private bool _inSeerArea;
    private bool _dirty = true;

    private const int CurrentConfigVersion = 3;

    public override bool Initialise()
    {
        // Display only. The internal name stays RitualRolls: it keys the settings file and config
        // folder, and changing it would orphan every existing install's saved rules.
        Name = "Ritual Roll Ranges";
        MigrateSettings();

        // Loaded mid-area, AreaChange has not fired yet.
        _inSeerArea = IsSeerArea(Safe.Read(() => GameController?.Area?.CurrentArea, null));

        var shipped = ShippedRules.Load(DirectoryFullName);
        _rules = new RuleSet(Settings, shipped);
        DebugWindow.LogMsg(
            $"[RitualRolls] {shipped.UniqueRules.Count} shipped rule(s), {shipped.IgnoredUniques.Count} shipped ignore(s).", 5f);
        return true;
    }

    /// <summary>
    /// A saved config keeps the old value of every setting, so a changed default only reaches an
    /// existing install through here.
    /// </summary>
    private void MigrateSettings()
    {
        if (Settings.ConfigVersion < 1)
        {
            // The border now grows inwards from a 1px gap, and 2px sits well at that inset.
            Settings.BorderThickness.Value = 2;
        }

        if (Settings.ConfigVersion < 2)
        {
            // Perfect is now green and near perfect yellow. Only swapped where still on the old
            // defaults, so a colour someone chose for themselves is left alone.
            if (Settings.PerfectColor.Value.ToArgb() == Palette.OldPerfectGold.ToArgb())
                Settings.PerfectColor.Value = Palette.Green;

            if (Settings.NearPerfectColor.Value.ToArgb() == Palette.OldNearPerfectGreen.ToArgb())
                Settings.NearPerfectColor.Value = Palette.Yellow;
        }

        if (Settings.ConfigVersion < 3)
        {
            // Thickness now ranges 1-3; an older saved value could sit above that.
            Settings.BorderThickness.Value = Math.Clamp(Settings.BorderThickness.Value, 1, 3);
        }

        Settings.ConfigVersion = CurrentConfigVersion;
    }

    public override void AreaChange(AreaInstance area)
    {
        Clear();
        _inSeerArea = IsSeerArea(area);
    }

    public override void Tick()
    {
        if (!Settings.Enable)
            return;

        var kind = OpenWindow();
        if (kind == WindowKind.None)
        {
            if (_windowOpen)
                Clear();

            return;
        }

        var now = Environment.TickCount64;
        var justOpened = !_windowOpen || kind != _windowKind;
        _windowOpen = true;
        _windowKind = kind;

        if (justOpened)
            _expandCurrentItems = true;

        // Settings changes mark the verdicts dirty; contents only need re-checking on a cadence.
        if (!justOpened && !_dirty && now - _lastScan < ScanIntervalMs)
            return;

        _lastScan = now;

        var elements = ReadWindowItems(kind) ?? new List<NormalInventoryItem>();
        var signature = Signature(elements, Settings.IncludeImplicits);

        if (justOpened || signature != _signature)
        {
            _signature = signature;
            _elements = elements;
            _items = RitualReader.Read(elements, Settings.IncludeImplicits);
            LearnRuleMods(_items);
            _dirty = true;
        }

        if (_dirty)
        {
            _verdicts = RollEvaluator.Evaluate(_items, Settings, _rules);
            _dirty = false;
        }
    }

    public override void Render()
    {
        if (!Settings.Enable || !_windowOpen || _verdicts.Count == 0)
            return;

        // Re-checked every frame so the borders vanish the frame the window closes, rather than
        // on the next scan.
        if (OpenWindow() != _windowKind)
            return;

        var thickness = Math.Clamp(Settings.BorderThickness.Value, 1, 3);
        const int gap = BorderGap;
        var hover = ReadHover();

        // Checked against every item in the window, not just the highlighted ones, and by cursor
        // position rather than the tooltip - ExileCore2 loses track of it while Alt is held.
        if (Settings.HideAllOnHover && HoveringWindowItem(hover))
            return;

        foreach (var verdict in _verdicts)
        {
            var highlighted = verdict.Tier != Tier.None;
            if (!highlighted && !Settings.ShowPercentForAll)
                continue;

            var rect = Safe.Read(() => verdict.Item.Element.GetClientRectCache, default);
            if (rect.Width <= 0 || rect.Height <= 0)
                continue;

            // The hovered item keeps its drawings unless asked otherwise - the tooltip opens beside
            // it, and its own border is the point of looking. Everything else that would sit on
            // top of the tooltip is skipped this frame, and the rest stay drawn.
            if (hover.IsOver(verdict.Item.Element, rect))
            {
                if (Settings.HideHoveredItem)
                    continue;
            }
            else if (hover.Tooltip is { } tip && rect.Intersects(tip))
            {
                continue;
            }

            // The border sits inside the item's own cell - a gap, then the thickness growing
            // inwards - so it can never touch the border of the item next to it.
            var left = rect.Left + gap;
            var top = rect.Top + gap;
            var right = rect.Right - gap;
            var bottom = rect.Bottom - gap;

            var bordered = highlighted && Settings.DrawBorders;
            if (bordered)
            {
                var color = verdict.Tier == Tier.Perfect ? Settings.PerfectColor.Value : Settings.NearPerfectColor.Value;
                DrawInsetBorder(left, top, right, bottom, thickness, color);
            }

            if (ShouldShowPercent(verdict.Tier) && verdict.Item.Mods.Count > 0)
            {
                var inset = bordered ? thickness : 0;
                var label = $"{RollEvaluator.AsPercent(verdict.Average)}%";
                var size = Graphics.MeasureText(label);
                Graphics.DrawTextWithBackground(
                    label,
                    new Vector2(left + inset + 1, bottom - inset - 1 - size.Y),
                    PercentColor(verdict.Average),
                    FontAlign.Left,
                    PercentBackground);
            }
        }
    }

    /// <summary>What the cursor is over this frame, and the tooltip it opened, if any.</summary>
    private readonly record struct HoverState(Vector2 Cursor, long Address, RectangleF? Element, RectangleF? Tooltip)
    {
        /// <summary>
        /// The cursor itself comes first: holding Alt for the advanced tooltip throws off
        /// ExileCore2's hover tracking, but not where the cursor is. The hovered element is the
        /// fallback - itself, or a child of the item sitting inside its rectangle.
        /// </summary>
        public bool IsOver(NormalInventoryItem item, RectangleF itemRect)
        {
            if (itemRect.Contains(Cursor))
                return true;

            if (Address == 0)
                return false;

            if (Safe.Read(() => item?.Address ?? 0, 0L) == Address)
                return true;

            return Element is { } hovered && itemRect.Contains(hovered.Center);
        }
    }

    private bool HoveringWindowItem(HoverState hover)
    {
        foreach (var element in _elements)
        {
            var rect = Safe.Read(() => element.GetClientRectCache, default);
            if (rect.Width > 0 && hover.IsOver(element, rect))
                return true;
        }

        return false;
    }

    /// <summary>
    /// The same lookup NinjaPricer and PreloadsRevised use: IngameState.UIHover, then its Tooltip.
    /// </summary>
    private HoverState ReadHover()
    {
        // The overlay covers the game window, so ImGui's cursor is in the same coordinates as
        // element rectangles - ExileMaps hit-tests game elements the same way.
        var cursor = ImGui.GetMousePos();

        var hover = Safe.Read(() => GameController?.IngameState?.UIHover, null);
        var address = hover == null ? 0 : Safe.Read(() => hover.Address, 0L);
        if (address == 0)
            return new HoverState(cursor, 0, null, null);

        var element = Safe.Read(() => hover.GetClientRectCache, default);
        var tooltip = Safe.Read(() => hover.Tooltip, null);
        RectangleF? tooltipRect = null;
        if (tooltip != null && Safe.Read(() => tooltip.IsValid && tooltip.IsVisible, false))
        {
            var rect = Safe.Read(() => tooltip.GetClientRectCache, default);
            if (rect.Width > 0 && rect.Height > 0)
                tooltipRect = rect;
        }

        return new HoverState(cursor, address, element.Width > 0 ? element : null, tooltipRect);
    }

    /// <summary>
    /// White at 0%, the near perfect colour at the threshold, the perfect colour at perfect - the
    /// same two colours the borders use, so the number and the border always agree. Anchoring the
    /// middle stop on the threshold also means the colour says which side of it a roll is on.
    /// </summary>
    private Color PercentColor(float quality)
    {
        if (!Settings.PercentGradient)
            return Settings.TextColor.Value;

        var perfect = Settings.PerfectColor.Value;
        var nearPerfect = Settings.NearPerfectColor.Value;
        var threshold = Math.Clamp(Settings.Threshold.Value / 100f, 0.01f, 1f);

        if (quality >= 0.9999f)
            return perfect;

        if (quality < threshold)
            return Lerp(Color.White, nearPerfect, quality / threshold);

        return Lerp(nearPerfect, perfect, (quality - threshold) / Math.Max(1f - threshold, 0.0001f));
    }

    private static Color Lerp(Color from, Color to, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return Color.FromArgb(
            255,
            (int)(from.R + (to.R - from.R) * t),
            (int)(from.G + (to.G - from.G) * t),
            (int)(from.B + (to.B - from.B) * t));
    }

    private bool ShouldShowPercent(Tier tier) => Settings.ShowPercentForAll || tier switch
    {
        Tier.Perfect => Settings.ShowPercentForPerfect,
        Tier.NearPerfect => Settings.ShowPercentForNearPerfect,
        _ => false,
    };

    /// <summary>
    /// Four filled bands rather than a stroked rectangle: ImGui centres a stroke on its path, so
    /// the thickness would spill half outwards. Bands put every pixel exactly where it is meant to be.
    /// </summary>
    private void DrawInsetBorder(float left, float top, float right, float bottom, int thickness, Color color)
    {
        if (right - left <= thickness * 2 || bottom - top <= thickness * 2)
            return;

        Graphics.DrawBox(new Vector2(left, top), new Vector2(right, top + thickness), color);
        Graphics.DrawBox(new Vector2(left, bottom - thickness), new Vector2(right, bottom), color);
        Graphics.DrawBox(new Vector2(left, top + thickness), new Vector2(left + thickness, bottom - thickness), color);
        Graphics.DrawBox(new Vector2(right - thickness, top + thickness), new Vector2(right, bottom - thickness), color);
    }

    private enum WindowKind
    {
        None,
        Ritual,
        Seer,
    }

    private const string SeerArea = "Moment of Zen";

    /// <summary>
    /// The window to read, if one is open. The Nameless Seer uses the ordinary NPC shop window -
    /// in maps that is the one ExileCore2 calls PurchaseWindowHideout - so it is only read in the
    /// Seer's area, and every other vendor is left alone.
    /// </summary>
    private WindowKind OpenWindow()
    {
        var ui = Safe.Read(() => GameController?.IngameState?.IngameUi, null);
        if (ui == null)
            return WindowKind.None;

        if (Settings.RitualWindow && Visible(Safe.Read(() => ui.RitualWindow, null)))
            return WindowKind.Ritual;

        if (Settings.NamelessSeer && _inSeerArea &&
            (Visible(Safe.Read(() => ui.PurchaseWindowHideout, null)) || Visible(Safe.Read(() => ui.PurchaseWindow, null))))
            return WindowKind.Seer;

        return WindowKind.None;
    }

    /// <summary>Checked once per area, not per frame.</summary>
    private static bool IsSeerArea(AreaInstance area) =>
        area != null && (Contains(Safe.Read(() => area.Name, null)) || Contains(Safe.Read(() => area.DisplayName, null)));

    private static bool Contains(string name) =>
        name != null && name.Contains(SeerArea, StringComparison.OrdinalIgnoreCase);

    private IList<NormalInventoryItem> ReadWindowItems(WindowKind kind)
    {
        var ui = Safe.Read(() => GameController?.IngameState?.IngameUi, null);
        switch (kind)
        {
            case WindowKind.Ritual:
                return Safe.Read(() => ui?.RitualWindow?.Items, null);

            case WindowKind.Seer:
                var shop = Visible(Safe.Read(() => ui?.PurchaseWindowHideout, null))
                    ? Safe.Read(() => ui.PurchaseWindowHideout, null)
                    : Safe.Read(() => ui?.PurchaseWindow, null);

                // Only the tab on screen: its items are the ones with rectangles to draw on.
                return Safe.Read(() => shop?.TabContainer?.VisibleStash?.VisibleInventoryItems, null);

            default:
                return null;
        }
    }

    private static bool Visible(Element element) =>
        element != null && Safe.Read(() => element.Address != 0 && element.IsVisible, false);

    /// <summary>
    /// Cheap fingerprint of the window's contents. A reroll or deferral puts new item entities in
    /// the slots, so element and entity addresses together change whenever the rewards do.
    /// </summary>
    private static long Signature(IList<NormalInventoryItem> elements, bool includeImplicits)
    {
        var signature = elements.Count * 1_000_003L + (includeImplicits ? 1 : 0);
        foreach (var element in elements)
        {
            var entityAddress = Safe.Read(() => element?.Item?.Address ?? 0, 0L);
            signature = unchecked(signature * 31 + (element?.Address ?? 0) + entityAddress);
        }

        return signature;
    }

    /// <summary>
    /// Fills in a rule's sliders from the item itself, so adding a rule by name never asks the
    /// user to type mod text. Existing thresholds are kept; mods not seen before are added at 0%.
    /// </summary>
    private void LearnRuleMods(List<RitualItem> items)
    {
        foreach (var item in items)
        {
            // Both copies: the user's persists, the shipped one only lives in memory, but its
            // sliders still need ranges from the item to be shown.
            if (_rules.UserRule(item.UniqueName) is { } userRule)
                MergeMods(userRule, item);

            if (_rules.ShippedRule(item.UniqueName) is { } shippedRule)
                MergeMods(shippedRule, item);
        }
    }

    /// <summary>
    /// Brings a rule's sliders into line with the item: one per ranged value, bounded by that
    /// value's own roll range. Existing thresholds are kept and clamped into the range; new values
    /// start ignored.
    /// </summary>
    private static void MergeMods(UniqueRule rule, RitualItem item)
    {
        // Drop sliders the user never set that do not belong to this unique. They carry no
        // choices, and this is what clears mods captured when labels were being read wrongly.
        rule.Mods.RemoveAll(m => item.Mods.All(x => x.ModId != m.ModId) &&
                                 m.MinimumPercent == 0 &&
                                 m.Values.All(m.IsIgnored));

        foreach (var mod in item.Mods)
        {
            var existing = rule.Mods.FirstOrDefault(m => m.ModId == mod.ModId);
            if (existing == null)
            {
                existing = new ModRule { ModId = mod.ModId };
                rule.Mods.Add(existing);
            }

            existing.Text = mod.Text;
            SyncValues(existing, mod);
        }
    }

    private static void SyncValues(ModRule rule, RolledMod mod)
    {
        var legacyPercent = rule.Values.Count == 0 ? rule.MinimumPercent : 0;

        for (var i = 0; i < mod.Values.Count; i++)
        {
            var rolled = mod.Values[i];
            if (i >= rule.Values.Count)
            {
                // Rules from before ranged sliders stored a 0-100 percentage; carry it over.
                var threshold = legacyPercent > 0
                    ? rolled.Low + (int)Math.Round((rolled.High - rolled.Low) * legacyPercent / 100.0)
                    : rule.Maximum ? rolled.High : rolled.Low;

                rule.Values.Add(new ValueRule { Low = rolled.Low, High = rolled.High, Threshold = threshold });
                continue;
            }

            var value = rule.Values[i];
            value.Low = rolled.Low;
            value.High = rolled.High;
            value.Threshold = Math.Clamp(value.Threshold, rolled.Low, rolled.High);
        }

        if (rule.Values.Count > mod.Values.Count)
            rule.Values.RemoveRange(mod.Values.Count, rule.Values.Count - mod.Values.Count);

        rule.MinimumPercent = 0;
    }

    private void Clear()
    {
        _elements = new List<NormalInventoryItem>();
        _items = new List<RitualItem>();
        _verdicts = new List<Verdict>();
        _signature = 0;
        _windowOpen = false;
        _windowKind = WindowKind.None;
        _dirty = true;
    }
}
