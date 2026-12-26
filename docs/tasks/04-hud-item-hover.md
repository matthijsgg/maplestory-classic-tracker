# 04: Item names and prices on hover, in the HUD

**Goal.** Pointing at an item in the HUD's drops shows its name, count, value and the price of one at the NPC and on the
Free Market, as the Drops panel did.

## Problem

The code still exists but serves only the old panel: `OverlayManager` line 74 creates `DropHover(() => _panels["drops"], …)`, and
`DropHover.Under` looks for a `DropHoverInfo` in an element's `Tag`, which only `DropGrid.Cell` sets. `HudView` draws its own
grid, sets no `Tag`, and its `HudItem` carries no prices. The HUD (default since 4940afb) therefore has no hover.

## Files

`App/Overlay/`: `HudView.xaml`, `HudView.xaml.cs` (`HudItem`, `Row`), `DropHover.cs`, `OverlayManager.cs`, `StatsContent.cs`
(`Hud`, `DropDetail`), `DropGrid.cs` (`DropHoverInfo`). Core: `HudDropList.cs`.

## Do

1. Give `HudItem` its detail lines, from the existing `StatsContent.DropDetail`, so both views always say the same. An item can
   have several `DropLine`s (`HudDropList` adds them up by name): count and value must match the number in the cell.
2. Set `Tag` in both HUD templates, icon grid and list. The "?" cell says "Picked up, but the name couldn't be read for
   certain" and the readings. "+N more" lists the hidden items with count and value (up to 12).
   An empty part of the cell must be hit too: the back brush is `Transparent`, not null; check the grid's gaps.
3. Point `DropHover` at the HUD panel when `Overlay.Hud` is on, else at the drops panel. Off while arranging, folded or hidden, or when Drops is switched off.
4. The tip must follow the HUD's text size and stay on the screen when the HUD is at an edge.
5. The HUD stays click-through. Only `GetCursorPos`, no hook, no mouse events.
6. README: say hover works in the HUD.

**Tests.** The App project has no tests and can't run on Linux. Put the choice and adding-up logic in Core (next to `HudDropList`) and
test it there: detail for one line, for several lines of one item, unpriced, not counted, unidentified, the hidden items.

**Done when** those pass, the app builds, and the report lists the manual check for Windows: grid, list, "+N", "?", folded,
arranging, 125% display scale, HUD at the right edge, a click on the HUD still reaching the game.

**Out of scope:** prices when pointing at items in the game's own inventory. That needs a new reader for the game's item window.
