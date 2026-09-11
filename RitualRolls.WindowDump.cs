using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ExileCore2;
using ExileCore2.PoEMemory.Components;
using ExileCore2.PoEMemory.MemoryObjects;

namespace RitualRolls;

/// <summary>
/// Writes every mod list on every item in the window, raw, beside the game's own tooltip lines.
/// It exists because the sub-lists are not all trustworthy in this client, and the only way to
/// tell which one is lying is to hold them up against what the item actually says.
/// </summary>
public partial class RitualRolls
{
    private void WriteWindowDump()
    {
        var builder = new StringBuilder();
        builder.AppendLine($"RitualRolls window dump - {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"{_elements.Count} item(s) in the window");

        for (var i = 0; i < _elements.Count; i++)
        {
            var entity = Safe.Read(() => _elements[i]?.Item, null);
            var mods = Safe.Read(() => entity?.GetComponent<Mods>(), null);

            builder.AppendLine();
            builder.AppendLine($"=== [{i}] {Safe.Read(() => mods?.UniqueName, "") ?? ""}  " +
                               $"rarity {Safe.Read(() => mods?.ItemRarity.ToString(), "?")}, " +
                               $"identified {Safe.Read(() => mods?.Identified.ToString(), "?")}, " +
                               $"path {Safe.Read(() => entity?.Path, "")}");

            if (mods == null)
            {
                builder.AppendLine("  (no Mods component)");
                continue;
            }

            // The component's own arrays, before ExileCore2 turns them into lists - tells an item
            // with no mods apart from one whose mods ExileCore2 fails to read.
            var raw = Safe.Read(() => (GameOffsets2.ModsComponentOffsets?)mods.ModsStruct, null);
            if (raw is { } r)
            {
                var size = Math.Max(1, ItemMod.STRUCT_SIZE);
                builder.AppendLine(
                    $"  raw arrays (bytes / ItemMod.STRUCT_SIZE {ItemMod.STRUCT_SIZE}): " +
                    $"implicit {r.implicitMods.Size} ({r.implicitMods.Size / size}), " +
                    $"explicit {r.explicitMods.Size} ({r.explicitMods.Size / size}), " +
                    $"enchant {r.enchantMods.Size}, scourge {r.ScourgeMods.Size}, crucible {r.crucibleMods.Size}; " +
                    $"item level {r.ItemLevel}, required level {r.RequiredLevel}, fractured {r.FracturedModsCount}");
            }
            else
            {
                builder.AppendLine("  raw arrays: unreadable");
            }

            DumpModList(builder, "EnchantedMods", Safe.Read(() => mods.EnchantedMods, null));
            DumpModList(builder, "CorruptionImplicitMods", Safe.Read(() => mods.CorruptionImplicitMods, null));

            builder.AppendLine("  HumanStats (the game's own tooltip lines):");
            foreach (var line in Safe.Read(() => mods.HumanStats, null) ?? new List<string>())
                builder.AppendLine($"    {line}");

            DumpModList(builder, "ItemMods", Safe.Read(() => mods.ItemMods, null));
            DumpModList(builder, "Read from raw arrays", RitualReader.ReadRawMods(mods, true));
            DumpModList(builder, "ExplicitMods", Safe.Read(() => mods.ExplicitMods, null));
            DumpModList(builder, "ImplicitMods", Safe.Read(() => mods.ImplicitMods, null));
        }

        try
        {
            var directory = Path.Combine(ConfigDirectory, "dumps");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"ritualrolls_window_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
            File.WriteAllText(path, builder.ToString());
            DebugWindow.LogMsg($"[RitualRolls] Wrote {path}", 10f);
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"[RitualRolls] Could not write the window dump: {ex.Message}", 10f);
        }
    }

    private static void DumpModList(StringBuilder builder, string name, List<ItemMod> list)
    {
        builder.AppendLine($"  {name} ({(list == null ? "null" : list.Count.ToString())}):");
        if (list == null)
            return;

        foreach (var mod in list)
        {
            var values = Safe.Read(() => mod.Values, null);
            var ranges = Safe.Read(() => mod.ValuesMinMax, null);
            var recordRanges = Safe.Read(() => mod.ModRecord?.StatRange, null);

            builder.AppendLine(
                $"    Name={Safe.Read(() => mod.Name, "")}  RawName={Safe.Read(() => mod.RawName, "")}  " +
                $"Record={Safe.Read(() => mod.ModRecord?.Key, "")}");
            builder.AppendLine(
                $"      values [{(values == null ? "" : string.Join(", ", values))}]  " +
                $"ranges [{Describe(ranges)}]  record ranges [{Describe(recordRanges)}]");
            builder.AppendLine($"      translation: {Safe.Read(() => mod.Translation, "")}");
        }
    }

    private static string Describe(ExileCore2.Shared.IntRange[] ranges) =>
        ranges == null ? "" : string.Join(", ", ranges.Select(r => r == null ? "null" : $"{r.Min}..{r.Max}"));
}
