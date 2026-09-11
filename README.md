# RitualRollRanges

ExileCore2 plugin that highlights uniques in the ritual reward window, and the Nameless Seer's window
in Moment of Zen, with perfect (green) or near perfect (yellow) rolls, and shows each one's average
roll percentage.

Each ranged mod scores by where it rolled in its range, and the item's percentage is the average:
`+15 to Strength (10–20)` is 50%, `60% increased Armour (40–60)` is 100%, so the item is 75% overall.

Higher is always treated as better. For mods that are better when lower, flip them to `<=` in
**Unique rules**.

**Unique rules** also let you set your own desired range for each mod of a unique. The item is then
highlighted whenever every mod meets its range, even if it falls short of the near perfect
threshold.

## Images

![Ritual reward window with highlighted uniques](images/1.png)

![Settings panel with a unique rule](images/2.png)

## Install

Install via PluginUpdater > Add > `https://github.com/bnc-anonymous/RitualRollRanges` > Clone
