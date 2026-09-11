using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ExileCore2;
using Newtonsoft.Json;

namespace RitualRolls;

/// <summary>
/// The shape of rules.json: rules maintained in the repository and shipped with the plugin.
/// The plugin only ever reads it, so a PluginUpdater pull never meets a local change to it.
/// </summary>
public class ShippedRules
{
    public string About { get; set; } = "";

    public List<string> IgnoredUniques { get; set; } = new List<string>();

    public List<UniqueRule> UniqueRules { get; set; } = new List<UniqueRule>();

    private const string ResourceName = "RitualRolls.rules.json";

    /// <summary>
    /// Embedded in the assembly first, so it does not matter which folder the HUD compiled into;
    /// the loose file beside the plugin second. A broken file is logged and treated as empty -
    /// a typo in shipped rules must never stop the plugin from loading.
    /// </summary>
    public static ShippedRules Load(string pluginDirectory)
    {
        try
        {
            using var stream = typeof(ShippedRules).Assembly.GetManifestResourceStream(ResourceName);
            if (stream != null)
            {
                using var reader = new StreamReader(stream);
                return Parse(reader.ReadToEnd(), "embedded rules.json");
            }

            var path = Path.Combine(pluginDirectory ?? "", "rules.json");
            if (File.Exists(path))
                return Parse(File.ReadAllText(path), path);
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"[RitualRolls] Could not load shipped rules: {ex.Message}", 15f);
        }

        return new ShippedRules();
    }

    private static ShippedRules Parse(string json, string source)
    {
        try
        {
            return JsonConvert.DeserializeObject<ShippedRules>(json) ?? new ShippedRules();
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"[RitualRolls] {source} is not valid, ignoring it: {ex.Message}", 15f);
            return new ShippedRules();
        }
    }
}

/// <summary>
/// Shipped rules and the user's own, read together. Nothing shipped is ever copied into the
/// user's settings unless they ask, so a later update to the shipped rules still reaches them.
///
/// Rules: a user rule for a unique replaces the shipped one for that unique as a whole.
/// Ignores: shipped ignores apply unless the user has un-ignored them, which is recorded as an
/// explicit "no" so the next update does not put them back.
/// </summary>
internal sealed class RuleSet
{
    private readonly RitualRollsSettings _settings;
    private readonly ShippedRules _shipped;

    public RuleSet(RitualRollsSettings settings, ShippedRules shipped)
    {
        _settings = settings;
        _shipped = shipped;
    }

    public ShippedRules Shipped => _shipped;

    // ---------------------------------------------------------------- ignores

    public bool IsIgnored(string name) =>
        !Contains(_settings.UnignoredUniques, name) &&
        (Contains(_settings.IgnoredUniques, name) || Contains(_shipped.IgnoredUniques, name));

    public bool IsShippedIgnore(string name) => Contains(_shipped.IgnoredUniques, name);

    public void SetIgnored(string name, bool ignored)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0)
            return;

        if (ignored)
        {
            _settings.UnignoredUniques.RemoveAll(n => RollEvaluator.SameName(n, name));
            if (!IsShippedIgnore(name) && !Contains(_settings.IgnoredUniques, name))
                _settings.IgnoredUniques.Add(name);
        }
        else
        {
            _settings.IgnoredUniques.RemoveAll(n => RollEvaluator.SameName(n, name));
            if (IsShippedIgnore(name) && !Contains(_settings.UnignoredUniques, name))
                _settings.UnignoredUniques.Add(name);
        }
    }

    // ---------------------------------------------------------------- rules

    public UniqueRule UserRule(string name) =>
        _settings.UniqueRules.FirstOrDefault(r => RollEvaluator.SameName(r.Name, name));

    public UniqueRule ShippedRule(string name) =>
        _shipped.UniqueRules.FirstOrDefault(r => RollEvaluator.SameName(r.Name, name));

    /// <summary>The rule that applies to a unique: the user's own if they have one, else the shipped one.</summary>
    public UniqueRule Effective(string name) => UserRule(name) ?? ShippedRule(name);

    /// <summary>Shipped rules the user has not replaced with their own.</summary>
    public IEnumerable<UniqueRule> ShippedInEffect =>
        _shipped.UniqueRules.Where(r => UserRule(r.Name) == null);

    /// <summary>
    /// Copies a shipped rule into the user's settings so it can be edited. From then on the
    /// user's copy wins, until they reset it.
    /// </summary>
    public UniqueRule Customise(string name)
    {
        var existing = UserRule(name);
        if (existing != null)
            return existing;

        var shipped = ShippedRule(name);
        var copy = shipped == null
            ? new UniqueRule { Name = name.Trim() }
            : JsonConvert.DeserializeObject<UniqueRule>(JsonConvert.SerializeObject(shipped));

        _settings.UniqueRules.Insert(0, copy);
        return copy;
    }

    /// <summary>Drops the user's copy, so the unique follows the shipped rule again.</summary>
    public void ResetToShipped(string name) =>
        _settings.UniqueRules.RemoveAll(r => RollEvaluator.SameName(r.Name, name));

    /// <summary>
    /// Everything currently in effect, in rules.json's own format - how the maintainer turns the
    /// rules they have built up in game into the next shipped file.
    /// </summary>
    public string Export()
    {
        var effectiveIgnores = _settings.IgnoredUniques
            .Concat(_shipped.IgnoredUniques)
            .Where(IsIgnored)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var rules = _settings.UniqueRules
            .Concat(ShippedInEffect)
            .OrderBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return JsonConvert.SerializeObject(new ShippedRules
        {
            About = _shipped.About,
            IgnoredUniques = effectiveIgnores,
            UniqueRules = rules,
        }, Formatting.Indented);
    }

    private static bool Contains(IEnumerable<string> names, string name) =>
        names.Any(n => RollEvaluator.SameName(n, name));
}
