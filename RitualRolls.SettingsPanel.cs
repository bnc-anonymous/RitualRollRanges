using System;
using System.Linq;
using System.Numerics;

namespace RitualRolls;

/// <summary>
/// The parts of the settings that the attribute-driven menu cannot express: lists the user grows
/// and prunes, and rules with one slider per mod.
/// </summary>
public partial class RitualRolls
{
    private static readonly Vector4 Dim = new Vector4(0.62f, 0.62f, 0.62f, 1f);
    private static readonly Vector4 PerfectText = new Vector4(0.24f, 0.90f, 0.35f, 1f);
    private static readonly Vector4 NearPerfectText = new Vector4(1.00f, 0.84f, 0.16f, 1f);
    private static readonly Vector4 Ignored = new Vector4(0.95f, 0.30f, 0.30f, 1f);
    private static readonly Vector4 IgnoredButton = new Vector4(0.62f, 0.14f, 0.14f, 1f);
    private static readonly Vector4 IgnoredButtonHovered = new Vector4(0.80f, 0.20f, 0.20f, 1f);

    private string _ignoreInput = "";
    private string _ruleInput = "";

    // A freshly added rule opens itself, and its section, on the next frame.
    private bool _openRulesSection;
    private string _openRuleName;

    // The current items section starts open, and reopens whenever a window opens.
    private bool _expandCurrentItems = true;

    public override void DrawSettings()
    {
        base.DrawSettings();

        DrawWindowContents();
        DrawIgnoreList();
        DrawUniqueRules();
        DrawGeneralSettings();

        // Any of the above may have moved a threshold. Re-judging is pure arithmetic on data
        // already read, so doing it after every settings frame is cheaper than tracking edits.
        _dirty = true;
    }

    private void DrawGeneralSettings()
    {
        if (!ImGui.CollapsingHeader("Settings"))
            return;

        ImGui.SeparatorText("Near perfect");
        SliderInt("Near perfect threshold", Settings.Threshold, 0, 100, ">= %d%%");
        Checkbox("Include implicit mods", Settings.IncludeImplicits);

        ImGui.SeparatorText("Borders");
        Checkbox("Draw borders", Settings.DrawBorders);
        SliderInt("Border thickness", Settings.BorderThickness, 1, 3, "%d px");
        ColorEdit("Near perfect", Settings.NearPerfectColor);
        ColorEdit("Perfect", Settings.PerfectColor);

        ImGui.SeparatorText("Roll percentage");
        Checkbox("Show on perfect items", Settings.ShowPercentForPerfect);
        Checkbox("Show on near perfect items", Settings.ShowPercentForNearPerfect);
        Checkbox("Show on all items, even unhighlighted", Settings.ShowPercentForAll);
        Checkbox("Use colour gradient, white to near perfect to perfect", Settings.PercentGradient);
        if (!Settings.PercentGradient)
            ColorEdit("Colour", Settings.TextColor);

        ImGui.SeparatorText("Hover");
        Checkbox("Hide all drawings on hover", Settings.HideAllOnHover);

        // Hiding everything already covers the hovered item, so this only matters with the above off.
        ImGui.BeginDisabled(Settings.HideAllOnHover);
        Checkbox("Hide current item drawing on hover", Settings.HideHoveredItem);
        ImGui.EndDisabled();

        ImGui.SeparatorText("Windows");
        Checkbox("Ritual reward window", Settings.RitualWindow);
        Checkbox("Nameless Seer window, in Moment of Zen", Settings.NamelessSeer);

        ImGui.SeparatorText("Debug");
        ImGui.BeginDisabled(!_windowOpen);
        if (ImGui.Button("Dump current items to file"))
            WriteWindowDump();
        ImGui.EndDisabled();

        if (!_windowOpen)
        {
            ImGui.SameLine();
            TextColored(Dim, "needs an open ritual reward or Nameless Seer window");
        }

        if (ImGui.Button("Export rules as rules.json"))
            WriteRulesExport();
    }

    private static void Checkbox(string label, ExileCore2.Shared.Nodes.ToggleNode node)
    {
        var value = node.Value;
        if (ImGui.Checkbox(label, ref value))
            node.Value = value;
    }

    private static void SliderInt(string label, ExileCore2.Shared.Nodes.RangeNode<int> node, int min, int max, string format)
    {
        var value = node.Value;
        ImGui.SetNextItemWidth(200);
        if (ImGui.SliderInt(label, ref value, min, max, format))
            node.Value = value;
    }

    private static void ColorEdit(string label, ExileCore2.Shared.Nodes.ColorNode node)
    {
        var color = node.Value;
        var vector = new Vector4(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
        if (ImGui.ColorEdit4(label, ref vector, ImGuiColorEditFlags.NoInputs | ImGuiColorEditFlags.AlphaBar))
        {
            node.Value = System.Drawing.Color.FromArgb(
                (int)(vector.W * 255), (int)(vector.X * 255), (int)(vector.Y * 255), (int)(vector.Z * 255));
        }
    }

    /// <summary>
    /// What is in the window right now, with each mod's roll. Doubles as the quickest way to
    /// build the lists: one click ignores a unique or starts a rule for it, no typing.
    /// </summary>
    private void DrawWindowContents()
    {
        // Open whenever it comes into view, and again whenever a window opens - ImGui
        // otherwise remembers a collapse forever, and this is the section you open the menu for.
        if (_expandCurrentItems)
        {
            ImGui.SetNextItemOpen(true);
            _expandCurrentItems = false;
        }
        else
        {
            ImGui.SetNextItemOpen(true, ImGuiCond.Appearing);
        }

        var window = _windowKind == WindowKind.Seer ? "Nameless Seer window" : "ritual reward window";
        if (!ImGui.CollapsingHeader($"Current items in {window}###currentItems"))
            return;

        if (!_windowOpen)
        {
            TextColored(Dim, "Open a ritual reward or Nameless Seer window to list its uniques.");
            return;
        }

        if (_verdicts.Count == 0)
        {
            TextColored(Dim, "No identified uniques.");
            return;
        }

        // Fixed widths, sized to the longer of each button's two labels, so the buttons form
        // columns and every name starts at the same x whatever state its buttons are in.
        var padding = ImGui.GetStyle().FramePadding.X * 2;
        var ruleWidth = Math.Max(ImGui.CalcTextSize("Add rule").X, ImGui.CalcTextSize("Edit rule").X) + padding;
        var ignoreWidth = Math.Max(ImGui.CalcTextSize("Ignore").X, ImGui.CalcTextSize("Unignore").X) + padding;
        var percentWidth = ImGui.CalcTextSize("100%").X;

        for (var i = 0; i < _verdicts.Count; i++)
        {
            var verdict = _verdicts[i];
            var item = verdict.Item;
            ImGui.PushID($"window{i}");

            var hasRule = _rules.Effective(item.UniqueName) != null;
            var ignored = _rules.IsIgnored(item.UniqueName);

            // Small-button height, but with a fixed width.
            ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, 0));

            if (ImGui.Button(hasRule ? "Edit rule" : "Add rule", new Vector2(ruleWidth, 0)))
            {
                if (hasRule)
                    OpenRule(item.UniqueName);
                else
                    AddRule(item.UniqueName);
            }

            ImGui.SameLine();
            if (ImGui.Button(ignored ? "Unignore" : "Ignore", new Vector2(ignoreWidth, 0)))
                _rules.SetIgnored(item.UniqueName, !ignored);

            ImGui.PopStyleVar();

            var color = verdict.Tier switch
            {
                Tier.Perfect => PerfectText,
                Tier.NearPerfect => NearPerfectText,
                _ => Dim,
            };

            // Every SameLine here is followed by a widget. A SameLine with nothing after it
            // pulls the next row up onto this one - which is how one unique's row once ended
            // with the next unique on it.
            ImGui.SameLine();

            // Right-aligned in a column as wide as "100%", so the digits and the names both line up.
            // Nothing to score is not a 0% roll.
            var label = item.Mods.Count == 0 ? "-" : $"{RollEvaluator.AsPercent(verdict.Average)}%";
            var columnStart = ImGui.GetCursorPosX();
            ImGui.SetCursorPosX(columnStart + percentWidth - ImGui.CalcTextSize(label).X);
            TextColored(color, label);

            ImGui.SameLine();
            ImGui.SetCursorPosX(columnStart + percentWidth + ImGui.GetStyle().ItemSpacing.X);
            var open = ImGui.TreeNodeEx($"{item.UniqueName}###node", ImGuiTreeNodeFlags.None);

            if (open)
            {
                if (item.Mods.Count == 0)
                    TextColored(Dim, "No ranged mods could be read from this item.");

                foreach (var mod in item.Mods)
                {
                    TextColored(mod.Quality >= 0.9999f ? PerfectText : Dim, $"{RollEvaluator.AsPercent(mod.Quality),3}%");
                    ImGui.SameLine();
                    TextWrapped($"{mod.Text}   [{mod.Detail}]");
                }

                ImGui.TreePop();
            }

            ImGui.PopID();
        }
    }

    private void DrawIgnoreList()
    {
        var shipped = _rules.Shipped.IgnoredUniques;
        var inEffect = Settings.IgnoredUniques.Count + shipped.Count(_rules.IsIgnored);

        // "###" splits the label from the ID. The count changes as entries are removed, and
        // with it in the ID the section counted as a new, closed one every time.
        if (!ImGui.CollapsingHeader($"Ignored uniques ({inEffect})###ignoredUniques"))
            return;

        ImGui.SetNextItemWidth(260);
        var submitted = ImGui.InputText("##ignoreInput", ref _ignoreInput, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((ImGui.Button("Add##ignore") || submitted) && AddIgnored(_ignoreInput))
            _ignoreInput = "";

        for (var i = 0; i < Settings.IgnoredUniques.Count; i++)
        {
            ImGui.PushID($"ignored:{Settings.IgnoredUniques[i]}");
            var name = Settings.IgnoredUniques[i];
            if (ImGui.SmallButton("Remove"))
            {
                _rules.SetIgnored(name, false);
                ImGui.PopID();
                break;
            }

            ImGui.SameLine();
            Text(name);
            ImGui.PopID();
        }

        // Shipped ignores. Turning one off is stored as an explicit "no", so it stays off
        // when the next update ships the same ignore again.
        for (var i = 0; i < shipped.Count; i++)
        {
            ImGui.PushID($"shippedIgnore:{shipped[i]}");
            var name = shipped[i];
            var ignored = _rules.IsIgnored(name);

            if (ImGui.SmallButton(ignored ? "Unignore" : "Ignore"))
            {
                _rules.SetIgnored(name, !ignored);
                ImGui.PopID();
                break;
            }

            ImGui.SameLine();
            if (ignored)
                Text(name);
            else
                TextColored(Dim, name);

            ImGui.SameLine();
            TextColored(Dim, ignored ? "shipped" : "shipped, unignored");
            ImGui.PopID();
        }
    }

    private void DrawUniqueRules()
    {
        if (_openRulesSection)
        {
            ImGui.SetNextItemOpen(true);
            _openRulesSection = false;
        }

        var shippedInEffect = _rules.ShippedInEffect.ToList();
        if (!ImGui.CollapsingHeader($"Unique rules ({Settings.UniqueRules.Count + shippedInEffect.Count})###uniqueRules"))
            return;

        TextColored(Dim, "Highlighted when every set slider is met. A slider at its loose end accepts any roll.");

        ImGui.SetNextItemWidth(260);
        var submitted = ImGui.InputText("##ruleInput", ref _ruleInput, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((ImGui.Button("Add##rule") || submitted) && AddRule(_ruleInput))
            _ruleInput = "";

        // The user's own rules. One that replaces a shipped rule offers a way back to it.
        for (var i = 0; i < Settings.UniqueRules.Count; i++)
        {
            var rule = Settings.UniqueRules[i];

            // Keyed on the name: keyed on the position, removing a rule handed every rule below
            // it the open or closed state of the one above.
            ImGui.PushID($"rule:{rule.Name}");

            var open = RuleNode(rule.Name, "rule");
            ImGui.SameLine();
            var enabled = rule.Enabled;
            if (ImGui.Checkbox("Enabled", ref enabled))
                rule.Enabled = enabled;

            ImGui.SameLine();
            var replacesShipped = _rules.ShippedRule(rule.Name) != null;
            if (ImGui.SmallButton(replacesShipped ? "Reset to shipped" : "Remove"))
            {
                if (open)
                    ImGui.TreePop();

                _rules.ResetToShipped(rule.Name);
                ImGui.PopID();
                break;
            }

            UnignoreButtonIfIgnored(rule.Name);

            if (open)
            {
                DrawRuleMods(rule, readOnly: false);
                ImGui.TreePop();
            }

            ImGui.PopID();
        }

        // Shipped rules the user has not replaced. Read-only here; customising copies one into
        // the user's own rules, where it can be changed.
        for (var i = 0; i < shippedInEffect.Count; i++)
        {
            var rule = shippedInEffect[i];
            ImGui.PushID($"shippedRule:{rule.Name}");

            var open = RuleNode(rule.Name, "shipped");
            ImGui.SameLine();
            TextColored(Dim, "shipped");

            ImGui.SameLine();
            if (ImGui.SmallButton("Customise"))
            {
                if (open)
                    ImGui.TreePop();

                _rules.Customise(rule.Name);
                OpenRule(rule.Name);
                ImGui.PopID();
                break;
            }

            UnignoreButtonIfIgnored(rule.Name);

            if (open)
            {
                DrawRuleMods(rule, readOnly: true);
                ImGui.TreePop();
            }

            ImGui.PopID();
        }
    }

    /// <summary>
    /// A rule's tree node, opened for one frame when something asked to show that rule. Its name is
    /// red when the unique is also ignored: the ignore wins, so the rule is doing nothing.
    /// </summary>
    private bool RuleNode(string name, string kind)
    {
        if (_openRuleName != null && RollEvaluator.SameName(_openRuleName, name))
        {
            ImGui.SetNextItemOpen(true);
            _openRuleName = null;
        }

        var ignored = _rules.IsIgnored(name);
        if (ignored)
            ImGui.PushStyleColor(ImGuiCol.Text, Ignored);

        var open = ImGui.TreeNodeEx($"{name}###{kind}", ImGuiTreeNodeFlags.None);

        if (ignored)
            ImGui.PopStyleColor();

        return open;
    }

    /// <summary>
    /// A red Unignore beside a rule whose unique is ignored, so the conflict can be cleared where
    /// it is noticed. Draws its own SameLine, and only when it draws the button, so a row never
    /// ends on a dangling SameLine.
    /// </summary>
    private void UnignoreButtonIfIgnored(string name)
    {
        if (!_rules.IsIgnored(name))
            return;

        ImGui.SameLine();
        ImGui.PushStyleColor(ImGuiCol.Button, IgnoredButton);
        ImGui.PushStyleColor(ImGuiCol.ButtonHovered, IgnoredButtonHovered);
        ImGui.PushStyleColor(ImGuiCol.ButtonActive, Ignored);

        if (ImGui.SmallButton("Unignore"))
            _rules.SetIgnored(name, false);

        ImGui.PopStyleColor(3);
    }

    private static void DrawRuleMods(UniqueRule rule, bool readOnly)
    {
        if (rule.Mods.Count == 0)
        {
            TextColored(Dim, "Mods appear once this unique is seen in a window.");
            return;
        }

        ImGui.BeginDisabled(readOnly);

        // Dir, Threshold, Range, Mod. The fixed columns come first so every slider lines up
        // whatever the mod is called; the name takes whatever width is left.
        var padding = ImGui.GetStyle().FramePadding.X * 2;

        // Room either side of each divider so nothing sits on a line. The padding is read when the
        // table begins, so it is pushed around it.
        var cellPadding = new Vector2(8, ImGui.GetStyle().CellPadding.Y);
        ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, cellPadding);

        var top = ImGui.GetCursorScreenPos().Y;
        var headers = new[] { "Dir", "Threshold", "Range", "Mod" };
        var columnStarts = new float[headers.Length];

        if (ImGui.BeginTable("mods", headers.Length, ImGuiTableFlags.SizingFixedFit))
        {
            ImGui.TableSetupColumn(headers[0], ImGuiTableColumnFlags.WidthFixed, ImGui.CalcTextSize(">=").X + padding);
            ImGui.TableSetupColumn(headers[1], ImGuiTableColumnFlags.WidthFixed, 160);
            ImGui.TableSetupColumn(headers[2], ImGuiTableColumnFlags.WidthFixed, RangeColumnWidth(rule));
            ImGui.TableSetupColumn(headers[3], ImGuiTableColumnFlags.WidthStretch);

            // The header row is drawn by hand rather than with TableHeadersRow, so each column's
            // position can be recorded for the dividers.
            ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
            for (var c = 0; c < headers.Length; c++)
            {
                ImGui.TableSetColumnIndex(c);
                columnStarts[c] = ImGui.GetCursorScreenPos().X;
                ImGui.TableHeader(headers[c]);
            }

            for (var m = 0; m < rule.Mods.Count; m++)
                DrawRuleModRows(rule.Mods[m], m);

            ImGui.EndTable();
            DrawColumnDividers(columnStarts, cellPadding.X, top, ImGui.GetItemRectMax().Y);
        }

        ImGui.PopStyleVar();

        ImGui.EndDisabled();
    }

    /// <summary>
    /// One row per ranged value. The direction belongs to the mod, so its toggle sits on the first
    /// row only; a second value's row carries just its own slider and range.
    /// </summary>
    private static void DrawRuleModRows(ModRule mod, int index)
    {
        ImGui.PushID($"mod{index}");
        var active = mod.Values.Any(v => !mod.IsIgnored(v));
        var rows = Math.Max(1, mod.Values.Count);

        for (var v = 0; v < rows; v++)
        {
            ImGui.TableNextRow();

            ImGui.TableNextColumn();
            if (v == 0 && ImGui.SmallButton(mod.Maximum ? "<=" : ">="))
                SetMaximum(mod, !mod.Maximum);

            ImGui.TableNextColumn();
            if (mod.Values.Count == 0)
            {
                TextColored(Dim, "seen soon");
            }
            else
            {
                var value = mod.Values[v];
                ImGui.PushID($"value{v}");
                var threshold = value.Threshold;
                ImGui.SetNextItemWidth(-1);
                if (ImGui.SliderInt("##threshold", ref threshold, value.Low, value.High, mod.Maximum ? "<= %d" : ">= %d"))
                    value.Threshold = threshold;

                ImGui.PopID();
            }

            ImGui.TableNextColumn();
            if (v < mod.Values.Count)
                TextColored(Dim, RangeText(mod.Values[v]));

            ImGui.TableNextColumn();
            var name = v == 0 ? Ellipsize(mod.Text, ImGui.GetContentRegionAvail().X) : $"value {v + 1}";
            if (v == 0 && active)
                Text(name);
            else
                TextColored(Dim, name);
        }

        ImGui.PopID();
    }

    /// <summary>
    /// 2px dividers between columns. ImGui's own table borders are fixed at 1px - the width is a
    /// constant in its source, not a style setting - so these are drawn as filled strips instead.
    /// Each sits on the edge between two columns: a column's content starts one cell-padding in
    /// from that edge.
    /// </summary>
    private static void DrawColumnDividers(float[] columnStarts, float cellPaddingX, float top, float bottom)
    {
        const float Width = 2f;
        var drawList = ImGui.GetWindowDrawList();
        var color = ImGui.GetColorU32(ImGuiCol.TableBorderLight);

        for (var c = 1; c < columnStarts.Length; c++)
        {
            var edge = MathF.Round(columnStarts[c] - cellPaddingX);
            drawList.AddRectFilled(new Vector2(edge - Width / 2, top), new Vector2(edge + Width / 2, bottom), color);
        }
    }

    private static string RangeText(ValueRule value) => $"{value.Low} - {value.High}";

    private static float RangeColumnWidth(UniqueRule rule)
    {
        var widest = ImGui.CalcTextSize("Range").X;
        foreach (var value in rule.Mods.SelectMany(m => m.Values))
            widest = Math.Max(widest, ImGui.CalcTextSize(RangeText(value)).X);

        return widest;
    }

    /// <summary>Trims text to fit a width, ending in "...", rather than letting the cell clip it mid-letter.</summary>
    private static string Ellipsize(string text, float width)
    {
        text ??= "";
        if (width <= 0 || ImGui.CalcTextSize(text).X <= width)
            return text;

        const string dots = "...";
        var keep = 0;
        var low = 0;
        var high = text.Length;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (ImGui.CalcTextSize(text[..mid] + dots).X <= width)
            {
                keep = mid;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return text[..keep].TrimEnd() + dots;
    }

    /// <summary>
    /// Flipping direction keeps each set threshold's number: "&gt;= 16" becomes "&lt;= 16".
    ///
    /// The one exception is a slider left at its loose end, which means "any roll". Keeping its
    /// number would turn "&gt;= 15" on 15-20 into "&lt;= 15" - the strictest setting there is - so it
    /// moves to the new loose end instead and keeps meaning "any roll".
    /// </summary>
    private static void SetMaximum(ModRule mod, bool maximum)
    {
        if (mod.Maximum == maximum)
            return;

        foreach (var value in mod.Values)
        {
            if (mod.IsIgnored(value))
                value.Threshold = maximum ? value.High : value.Low;
        }

        mod.Maximum = maximum;
    }

    // ImGui's Text, TextColored and TextWrapped treat their argument as a printf format, in
    // Hexa.NET.ImGui as in ImGui.NET before it, so every '%' - and mod text is full of them - was
    // being read as a format specifier and mangling the line. Everything drawn goes through these.
    private static string Escape(string text) => (text ?? "").Replace("%", "%%");

    private static void Text(string text) => ImGui.Text(Escape(text));

    private static void TextColored(Vector4 color, string text) => ImGui.TextColored(color, Escape(text));

    private static void TextWrapped(string text) => ImGui.TextWrapped(Escape(text));

    private bool AddIgnored(string name)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0 || _rules.IsIgnored(name))
            return false;

        _rules.SetIgnored(name, true);
        return true;
    }

    private void OpenRule(string name)
    {
        _openRulesSection = true;
        _openRuleName = name;
    }

    /// <summary>
    /// Opens the user's rule for a unique, creating it - from the shipped rule if there is one -
    /// when they do not have one yet. Newest first, and opened, so it is the one in front of you.
    /// </summary>
    private bool AddRule(string name)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0)
            return false;

        var rule = _rules.Customise(name);

        // If it is on screen right now, its sliders can appear immediately.
        var visible = _items.FirstOrDefault(i => RollEvaluator.SameName(i.UniqueName, name));
        if (visible != null)
            MergeMods(rule, visible);

        OpenRule(rule.Name);
        return true;
    }

    private void WriteRulesExport()
    {
        try
        {
            var directory = System.IO.Path.Combine(ConfigDirectory, "dumps");
            System.IO.Directory.CreateDirectory(directory);
            var path = System.IO.Path.Combine(directory, $"rules_{DateTime.Now:yyyyMMdd_HHmmss}.json");
            System.IO.File.WriteAllText(path, _rules.Export());
            ExileCore2.DebugWindow.LogMsg($"[RitualRolls] Wrote {path}", 10f);
        }
        catch (Exception ex)
        {
            ExileCore2.DebugWindow.LogError($"[RitualRolls] Could not export rules: {ex.Message}", 10f);
        }
    }
}
