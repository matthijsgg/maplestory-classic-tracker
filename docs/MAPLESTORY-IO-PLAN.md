# Plan: game data from maplestory.io instead of meowdb

The app needs game data: monster EXP, which monsters live on a map, NPC sell prices, real item names, potion
effects and icons. Until now that was waiting on NiaDB (meowdb) or on CSVs the player made by hand.
maplestory.io serves the same data, read from the MapleStory Classic World client, through a public JSON API.
This plan switches to it. It also adds a checkbox that leaves looted potions and food out of profit (step 0,
which needs no API), turns potion use into cost (6), finds potion buy prices (8), turns the Drops panel into an
icon grid (9) and prepares Free Market prices next to NPC prices (10).

Read [IMPROVEMENT-PLAN](IMPROVEMENT-PLAN.md) step 5 and [ITEM-NAMES-PLAN](ITEM-NAMES-PLAN.md) part B first: this
plan replaces both.

## Progress (2026-12-04)

| Step | State |
|---|---|
| 0 Remove consumables from profit | Done |
| 1 Network access | Done. No byte-array GET: `item/{id}` carries the icon as base64, with the same pixels as `item/{id}/icon`, so icons cost no extra request |
| 2 Pick the build | Done |
| 3 Client and cache | Done (`GameDataClient`, `GameDataStore`). Lists are `mob`, `item` and `map` (the map list is needed for step 4) |
| 4 Monsters on the map | Done. MCW ids are small (Snail = mob 2, Snail Hunting Ground I = map 40). Maps of one name in one region (Maple Road has two "Mushroom Town"s) count together, up to 3 |
| 5 NPC prices and item names | Done. The `NpcSell` column was already optional |
| 9 Drops icon grid | Done (overlay and stats window; the main window has no drops list). Not checked on screen yet |
| 6 Potion cost | Done at 1366×768: meat and Lemon score 0, the next item 49+, empty slots 57+. **Not at 1920×1080**: `QuickSlotReader.Find` needs the slot border's exact colour, which the stretched picture blurs. "Status Cure" isn't a subcategory in 1.2; the consumables are `Potion`, `Food and Drink` and `Consumable` (Pure Water, Red Bean Porridge, …) |
| 8 Shop window | Only the `shop-window` diagnostics frame. Waits for those frames |
| 7 meowdb narrowed | Done |
| 10a, 10b | Done |
| 10c | Cozy Markets done (2026-12-05): the player's own key, Zenith or Windia, `CozyMarkets/CozyMarketsClient.cs` |

## 1. What maplestory.io has (checked 2026-12-04)

- **Region `MCW` = MapleStory Classic World.** The builds are `1`, `CBT2` and `1.2`. **`1.2` is the live game.
  Never use a beta build (`CBT…`).**
- Base address: `https://maplestory.io/api/MCW/{version}/`. API description: `/swagger/V3/swagger.json`.
  There's no robots.txt and no terms page; the API docs give the license as "Unlicensed" and the contact is
  Senpai (Discord, inumedia@inumedia.net). Responses go through Cloudflare's cache (`max-age=86400`).
- IDs are the same as meowdb's: King Bloctopus is 1026 in both, with the same stats (level 38, 1,429 HP, 86 EXP).

| Endpoint | What we use | Example |
|---|---|---|
| `GET /api/wz` | the list of builds: `region`, `mapleVersionId`, `isReady`, `hasImages` | 630 entries, ~64 KB |
| `mob` | every monster: id, name, level | 130 in `1.2` |
| `mob/{id}` | `meta.exp` (solo EXP), `meta.maxHP`, `meta.level` | Snail: 2 EXP, 45 HP |
| `mob/{id}/icon` | a PNG of the monster | |
| `map?searchFor=` | maps: id, `name`, `streetName` | 378 in `1.2` |
| `map/{id}` | `mobs[]`: every spawn on the map, by monster id | Henesys Hunting Ground I: 7 kinds, 39 spawns, ~100 KB |
| `item` | every item: id, name, `typeInfo` (category, subcategory) | 7,581 in `1.2`, a few MB |
| `item/{id}` | `metaInfo.price` (the in-game "Sells to NPCs for"), `consumeSpec` (hp, mp, …) | Red Potion: 5 mesos, hp 100 |
| `item/{id}/icon` | the item's PNG, as the inventory and quick slots show it | |
| `/api/wz/MCW/{version}/{path}` | raw game files, one node per request (children, type, value): a map's background layers (`Map/Map/Map0/{id:D9}.img/back/{n}/bS`, `no`, `type`, `x`, `y`, …) and their pictures (`Map/Back/{bS}.img/back/{no}`: the PNG as base64, plus `/origin`), for the share picture's scenery | Henesys Hunting Ground II: 5 layers, ~45 requests |

**Not there:** drops, NPC shop buy prices, Free Market prices. Drops aren't needed: the pickup log says what was
looted, and each pickup is valued at its NPC sell price. Shops: only which maps have a grocer (`map/{id}.npcs`,
`npc/{id}.function`), not what they charge (step 8). Free Market prices: step 10.

**No "latest" address:** `/api/MCW/latest/...` gives a 404, so the app picks the build itself (step 2).

## Step 0: "Remove consumables from profit" checkbox (no API needed)

Potions and food picked up are drunk, not sold, so a player may not want their NPC value counted as profit.

- **Setting:** `AppSettings.Profit.LeaveOutConsumables` (new `ProfitSettings`, default off). Checkbox on the
  Prices tab: **"Remove consumables from profit"**, with the hint "Potions and food you pick up don't count as
  income. They still show under Drops."
- **What counts as a consumable:** an item in the player's potion and food list
  ([ConsumableCatalog](../src/MapleTracker.Core/Pricing/ConsumableCatalog.cs)). From step 3 on, also every item
  maplestory.io puts in category `Consumable` with subcategory `Potion`, `Food and Drink` or `Status Cure`.
  Add `PriceBook.IsConsumable(name)`, which asks both. Arrows, throwing stars and scrolls are *not* consumables
  here.
- **Where it applies:**
  - [TrackerSession.Snapshot](../src/MapleTracker.Core/Tracking/TrackerSession.cs): `DropLine` gets
    `IsConsumable`. With the box on, consumable lines are left out of `npcValue`, `fmValue` and the unpriced
    count.
  - [MapStats.Lines](../src/MapleTracker.Core/Tracking/MapStats.cs): keep the value of consumables apart
    (`MapLine.ConsumablesNpcValue`, `…FmValue`) instead of leaving them out, so that saved sessions can follow
    the box later.
  - [SessionLog](../src/MapleTracker.Core/Tracking/SessionLog.cs) / `SessionMapRecord`: save
    `ConsumablesNpcValue` and `ConsumablesFmValue` per map line (older lines have none: 0).
  - [MapTierList](../src/MapleTracker.Core/Tracking/MapTierList.cs) (line 151) and
    [Goals.Worth](../src/MapleTracker.Core/Tracking/Goals.cs): subtract the consumable value when the box is on.
    History and the tier list then follow the box, including for old sessions as far as they have the field.
  - The session's saved `Profit` (History chart) is written with the box as it was at the time. The tooltip
    says so.
- **UI:** in the Drops list (overlay and main window), a consumable that isn't counted shows its value greyed
  out and struck through, with the tooltip "Not counted: Remove consumables from profit is on." Once the Drops
  panel is a grid (step 9), its cell is dimmed instead.
- **Tests:** a session with Red Potion ×10 (NPC 5) and Snail Shell ×10 (NPC 1): profit 60 with the box off,
  10 with it on; unpriced count unchanged; a map line keeps the 50 apart; the tier list follows the box for a
  saved session.

**Done when:** ticking the box changes the profit tile, the overlay, the goal worth and the map tier list right
away, without restarting.

## Step 1: Network access

- Add `maplestory.io` to [AllowedHosts](../src/MapleTracker.Core/Network/AllowedHosts.cs) (exact host, HTTPS,
  as today). Update `NetworkIsolationTests`.
- [GatedHttpClient](../src/MapleTracker.Core/Network/GatedHttpClient.cs): add a byte-array GET for icons
  (`Accept: image/png`), with the same host check and the same redirect rules. Update `GatedHttpClientTests`.
- User-Agent: `{AppInfo.Name}/{AppInfo.Version} (+{AppInfo.ProjectUrl})`. **No email address**: maplestory.io
  doesn't ask for one, and the player's address stays on their PC.
- Pacing: one request at a time, at least 1 second apart (`RequestPacer` with its own gap). On 429 or 403 stop
  all maplestory.io requests for the rest of the run, keep using the cache, and show it in Settings.
- Setting `AppSettings.GameData.Enabled` (default **on**, since this host has no approval step), with a switch
  in Settings: "Download game data from maplestory.io". Off means no requests at all; the cache is still used.

## Step 2: Pick the build at startup

New `GameDataVersion` in `MapleTracker.Core/GameData`:

1. At startup (in the background, after the window is up) fetch `GET /api/wz`.
2. Keep the entries with `region == "MCW"`, `isReady == true` and a `mapleVersionId` of only digits and dots
   (`^\d+(\.\d+)*$`). That leaves out `CBT2` and any later `CBT…`.
3. Take the highest by number (`System.Version`, so `1.10` beats `1.9`). Today: `1.2`.
4. Save it as `AppSettings.GameData.Version`, with when it was checked. If the request fails, or the setting is
   off, use the saved version; with none saved, there's no game data (the app works as today).
5. Log a version change in `diag.log`, and show the build in Settings ("Game data: Classic World 1.2, checked
   today").

**Limits:** Cloudflare can serve the list up to 24 hours old, so a new build shows up a day late at most. A
future beta named with only digits would be taken; add a setting to pin a version if that ever happens.

**Tests:** `/api/wz` with `1`, `CBT2`, `1.2` → `1.2`; adding `1.10` → `1.10`; `1.3` with `isReady: false` →
`1.2`; a failed request → the saved version; nothing saved and a failed request → none.

## Step 3: The game data client and its cache

New `GameDataClient` (`MapleTracker.Core/GameData`), on the same pattern as
[MeowDbClient](../src/MapleTracker.Core/MeowDb/MeowDbClient.cs): gated client, pacer, disk cache.

- **Cache:** `%LOCALAPPDATA%\maplestory-classic-tracker\cache\maplestory-io\MCW\{version}\`, one file per
  response (`mobs.json`, `items.json`, `map\{id}.json`, `mob\{id}.json`, `item\{id}.json`, `icon\item\{id}.png`).
  A build's data never changes, so files never expire. A new version gets a new folder; remove folders of older
  versions after the new one has loaded.
- **Loaded once per version:** `mob` (all monsters) and `item` (all items: names and categories, a few MB).
  Items are stored as `GameItem(Id, Name, Category, SubCategory)` with a name index (case-insensitive).
- **Loaded when needed, then cached:** `map/{id}` when the player enters a map; `mob/{id}` for each monster on
  it; `item/{id}` the first time an item is picked up or priced; icons as step 6 needs them.
- **Request budget:** startup 1 (`/api/wz`); a new build 2 (lists); a map the first time 1 + its monsters (3 to 7).
  A normal session sends a handful of requests, never a burst. A map's scenery, only when a share picture shows the map: about 7 per
  layer, at most 12 layers, once per map and build (`MapSceneLoader`); not-there answers are cached too.
- Credit wherever this data appears (Settings, the monster and price lists): "Game data: maplestory.io".

**Tests:** with a fake handler: lists load once, details are cached on disk and not asked for again, a new
version uses a new folder, 429 stops requests and serves the cache.

## Step 4: Monsters on the map

Replaces the guesswork in [MonsterBook.OnMap](../src/MapleTracker.Core/Monsters/MonsterBook.cs) (drops that
few monsters drop, repeated EXP amounts).

- **Minimap name → map id.** [MinimapReader](../src/MapleTracker.Vision/Readers/MinimapReader.cs) already reads
  the region and the map name; the region is maplestory.io's `streetName`. Find the map whose `streetName` and
  `name` match (with `MapNames.Same` for OCR mistakes). Names alone repeat ("Mushroom Town" ×3), so with no
  region read, use the name only when it's unique. `TrackerSession.FeedMapName` needs the region passed along.
- **Map → monsters:** the distinct ids in `map/{id}.mobs`, each with name and `meta.exp` from `mob/{id}`.
  Plug this into `TrackerSession.MobsForMap` (exists, used by [KillTracker](../src/MapleTracker.Core/Tracking/KillTracker.cs)).
  Kills are then named by exact EXP among the map's real monsters.
- **The monster CSV goes** (decided 2026-12-04): remove `MonsterCsv`, the import and export on the Monsters
  page, `monsters.json` loading, `MonsterBook.OnMap`'s guessing, and their tests (`MonsterBookTests`, the CSV
  cases). `TrackerSession.Monsters` is replaced by the game data's monsters. Leave an old `monsters.json` on
  disk alone; just stop reading it. Update the README's Monsters section.

**Tests:** Henesys Hunting Ground I → its 7 monsters; "Mushroom Town" with region → one map, without → none;
a kill of exactly one monster's EXP gets its name.

**Done when:** on a new map, the overlay names kills from the first kill on, without any CSV.

## Step 5: NPC prices and item names

- **NPC sell price:** `PriceBook.Get` fills `NpcSellPrice` from `item/{id}.metaInfo.price` when the player's own
  prices and the potion list have none. New `PriceSource.GameData`. The player's own price always wins.
- **Item names:** the full item list becomes a list of real names for
  [ItemNameMatcher.Snap](../src/MapleTracker.Core/Parsing/ItemNameMatcher.cs). This is ITEM-NAMES-PLAN part B
  without meowdb: misread names snap to the real item, and names the game cuts off ("Green Mushroo...") get
  finished. Snap against items that can drop (Etc, Use, Equip, not Cash) to keep the list short.
- **The price CSV:** still imports and exports. Its `NpcSell` column becomes optional (an override), and
  `NpcBuy` stays the way to give buy prices.
- Checked 2026-12-04 against the player's potion and food table: Apple 2, Watermelon 192, Elixir 500, Drake's
  Blood 300, the same in both. Check one Etc item against "Sells to NPCs for" in game once.

**Tests:** an unpriced Snail Shell gets 1 from game data; a typed-in price wins; "Sguis?y Liquid" snaps to
"Squishy Liquid"; "Green Mushroo" snaps to the one item name starting with it (look the real name up in the
item list first).

## Step 6: Potion cost (quick slots → used potions → profit)

Profit already subtracts `PotionCost` (used × buy price), but nothing feeds it: the quick slot reader
([QuickSlotReader](../src/MapleTracker.Vision/Readers/QuickSlotReader.cs), done) reads counts and icons, and
[TrackerEngine.FeedQuickSlots](../src/MapleTracker.Vision/TrackerEngine.cs) only counts per *slot*, for
`diag.log`. This step names each slot's item, so usage becomes potion cost. It replaces IMPROVEMENT-PLAN 5c.

**6a. The list of potions and food (from game data).**
- Every item with category `Consumable` and subcategory `Potion`, `Food and Drink` or `Status Cure`.
- Effect from `item/{id}.metaInfo.consumeSpec`, keys seen: `hp`, `mp` (amount), `hpR`, `mpR` (% of max),
  `pad` (Attack Power; other stat keys likely `mad`, `pdd`, `mdd`, `acc`, `eva`, `speed`, `jump`: check one item
  each before mapping) and `time` (buff length in **ms**: 300000 = 5 minutes). Red Potion `{hp: 100}`, Elixir
  `{hpR: 35, mpR: 35}`, Drake's Blood `{pad: 12, time: 300000}`; all match the player's table.
- NPC sell price from `metaInfo.price`.
- [ConsumableCatalog](../src/MapleTracker.Core/Pricing/ConsumableCatalog.cs) is filled from this. The player's
  CSV now only adds **buy prices** (see 6d); its effect and sell columns are left out on import when game data
  has the item, and are only used for an item game data doesn't know.

**6b. Name each slot by its icon.**
- Icons: `item/{id}/icon` for the consumables of 6a only (a few dozen PNGs, cached per version). Never in the
  repo, never shown anywhere except the app's own Drops grid (step 9).
- The slot's picture is `QuickSlotReading.Icon` (26×28, in game pixels, so also right in the stretched 1920×1080
  mode) with `IconMask` (the key letter and count digits masked out). The PNG is a bit smaller (Snail Shell
  26×27, Red Potion 27×30 with its `iconOrigin`), so try every offset that keeps the PNG within ±4 px of the
  slot's centre.
- Score: mean colour difference over pixels that are opaque in the PNG (alpha ≥ 128) *and* in the mask.
  Take the best item only if its score is under a threshold *and* clearly beats the second best (as
  `ItemNameMatcher` does with names). Thresholds come from the sample frames: meat (slot T) and Lemon (slot V)
  in `samples/user/diag-frames`, both modes.
- Cache the answer per slot by `IconHash` (exists). A slot whose icon changes is named again. A slot that
  matches nothing is left out of potion cost and logged once in `diag.log` (`quickslot.unknown-icon`, with
  diagnostics a frame).

**6c. Count use.**
- Feed [ConsumableTracker](../src/MapleTracker.Core/Tracking/ConsumableTracker.cs) per *item*, not per slot,
  through `TrackerSession.FeedPotionCount(item, count)`. A quick slot shows the item's total in the inventory, so
  two slots with the same item show the same number: feed it once.
- A count that drops is use. A drop of more than 10 in one reading (one per second) is not drinking but selling
  or dropping the stack: log it, don't count it.
- A count that rises is a restock (`Restocked`): on a map with a shop that sells it, that shop is remembered
  (exists).
- **Looted potions cost nothing.** A rise on a map without a shop, right after a pickup of that item, is loot:
  keep those as free units per item, and use them up first, at no cost. This matters with step 0 on: a looted
  potion then neither counts as income nor costs a buy price when drunk.
- Potion cost per map line already exists (`MapStats.Entry.Potions`).

**6d. Buy prices.** See step 8 for where they come from. With no buy price known, the potion still counts as
used, its cost is 0 and Profit says "N potions unpriced", like unpriced drops.

**6e. Show it.**
- Profit section: "Potions −6,000" (exists), and in the stats window one line per item: "Red Potion ×120 ·
  −6,000", with "(40 looted, free)" when some were free.
- Goals' meso worth and the map tier list already subtract `PotionCost`.
- Potion tracking needs game data loaded (it used to wait for meowdb). Without game data, slots are only logged,
  as today.

**Tests:** icon matching on the sample frames (meat, Lemon), both modes; a slot whose item changes; 150 → 149 →
147 is 3 used; 150 → 120 in one reading is not use; a rise on a shop map remembers the shop; 5 looted then 8
drunk costs 3 × price; two slots with one item count once.

**Done when:** a session where the player drinks potions shows the right count and cost in Profit, and
`diag.log` names every quick slot's item.

## Step 7: Narrow meowdb down to Free Market prices

> **Dropped (2026-12-13):** meowdb was never switched on and has been removed from MapleTracker (client, settings,
> host and tab). Kept for the record only.

The NiaDB request stays open (decided 2026-12-04), because meowdb is still a possible source of Free Market
prices (step 10). Once steps 2–5 work:

- Keep [MeowDbClient](../src/MapleTracker.Core/MeowDb/MeowDbClient.cs), its settings, the gate and the
  `meowdb.com` host. Remove what game data now covers: `GetMonsterAsync` and `GetMapAsync`, and the plans to
  parse monster, map and item pages for EXP, drops, potions or icons (IMPROVEMENT-PLAN 5b–5d, ITEM-NAMES-PLAN
  part B). The Settings page then says what meowdb is for: Free Market prices, once NiaDB approves.
- Update README (network section, status table), IMPROVEMENT-PLAN step 5 and ITEM-NAMES-PLAN part B to point
  here.

## Step 8: Buy prices from the shop window

maplestory.io has **no shop prices**: NPC records have no item list (`isShop` is false even for a grocer, e.g.
Luna (212) in Henesys Department Store, `function: "Grocer"`). The sell price says nothing reliable about the
buy price. So the app reads them from the game's own shop window (decided 2026-12-04).

**What the window looks like** (`samples/user/temp shop image.webp`, a scaled screenshot, not a game frame):
- Two halves. **Left: the shop.** NPC portrait with "LEAVE STORE" and "BUY ITEM" buttons; tabs "All" and "Buy
  Back"; a list of rows, each an icon, the item name (cut with "..." when long: "Return Scroll - Nearest To...")
  and under it a coin and the price ("1,000 Mesos"); a scrollbar. About 6 rows show at a time.
- **Right: the player's inventory**, with "SELL ITEM", the player's mesos ("8,903") and tabs Equip, Use, Set-up,
  Etc.
- A hover tooltip can cover part of the list.

**The reader** (`ShopWindowReader` in `MapleTracker.Vision/Readers`):
- **Find** the window by its "LEAVE STORE" / "BUY ITEM" buttons (OCR, as `MinimapReader` finds "MINI MAP"). Look
  only while the current map has NPCs (game data, `map/{id}.npcs`), so hunting maps cost nothing.
- **Only the "All" tab.** The "Buy Back" tab lists the player's own sold items at buy-back prices: read the
  tabs and skip the list unless "All" is the active (pink) one.
- **Each row:** read the name with OCR and snap it to the item list (`ItemNameMatcher`, cut-off ends allowed);
  when two items fit, the row's icon decides (matched as in 6b, against those items' icons). Read the price
  line and parse "1,000 Mesos" (`AmountText`). A row that doesn't read cleanly (tooltip over it, '?' in the
  price) is skipped; it is read again on the next pass.
- **Scrolling:** each pass adds the rows in view. As the player scrolls, the whole list fills in. Read through a
  `ChangeGate`, so an unchanged window costs nothing.
- **Bonus:** the right half's meso count is the inventory meso count: feed it to `MesoTracker.FeedInventory`,
  as the inventory reader does.

**Storing the prices:** new `ShopPrices` (`shops.json` next to `prices.json`, on this PC only): per shop map
(map id, or region + name), each item id with its price and the date it was read. A newer reading replaces an
older one. It gives every item's **NPC buy price** (potions, food, arrows, throwing stars, scrolls), and fills
`ConsumableCatalog`'s `Shops`, so "the shop where you last restocked" (6c) has real prices. A price the player
typed in still wins.

**Frames to build it from:** the webp shows the layout but isn't a game frame. With diagnostics on, the app
saves a frame the first time it finds "LEAVE STORE" in a session (new `ScreenshotPolicy` reason
`shop-window`), so the player's next visit to a grocer, in each screen mode, gives the real frames. Tune the
row layout and the OCR on those, and add them as Vision tests.

**Fallback,** if reading the window doesn't work out: the player's potion and food CSV gives **buy prices only**:
`Name` (or `ItemId`) and `Shops` ("Henesys Department Store: 50 | Ellinia Department Store: 48"), or one
`NpcBuy` for "the same everywhere". Everything else in it is optional (6a).

**Tests:** on saved frames: every visible row's name and price; the Buy Back tab gives nothing; a cut-off name
snaps to the right item; a row under a tooltip is skipped. Unit tests: a newer price replaces an older one; a
typed price wins; `Shops` fills from `ShopPrices`.

**Done when:** after opening a grocer and scrolling once through its list, every potion it sells has a buy
price, and potion cost (step 6) uses it.

## Step 9: The Drops panel as an icon grid

Today the Drops section lists "5× Snail Shell · 5" lines
([StatsContent.DropRows](../src/MapleTracker.App/Overlay/StatsContent.cs), cut at `maxLines` with "+N more", so
items disappear). It becomes a grid of item icons that always shows every item, without growing past a fixed
size.

- **Each cell:** the item's icon (from game data, step 3), centred. With a count above 1, the count bottom
  right as "5x", in small bold text with a dark outline so it reads over any icon. A count of 1 shows nothing.
- **No icon** (game data off, not loaded yet, or a name that matched no item): the cell shows the first letters
  of the name, in the same cell size.
- **Never an empty row:** 4 items are 2 rows, 7 items 3 rows.
- **No scrollbar in the overlay** (decided 2026-12-04): overlay panels are click-through
  ([PanelWindow](../src/MapleTracker.App/Overlay/PanelWindow.cs)), so a scrollbar there couldn't be used. No
  turning pages either: too distracting. Instead, the overlay grid **shrinks its cells, then stops**, inside a
  fixed largest size (3 × 4 cells of 32 px, at the default font size):

  | Items | Overlay grid | Icon size |
  |---|---|---|
  | 1–12 | 3 columns, up to 4 rows | 32 px (full size) |
  | 13–20 | 4 columns, up to 5 rows | 24 px |
  | 21+ | 4 × 5: the 19 most picked up, and a last cell "+N" | 24 px |

  The "+N" cell says how many more there are; they're all in the stats window and the main window. 24 px is the
  smallest an item stays recognisable; check it on screen and adjust.
- **Order:** most picked up first, as today. A new item goes in its place in the order.
- **Consumables left out by step 0:** the cell is dimmed.
- **Stats window and main window:** these are normal windows, so the grid there shows **every item** at full
  size, 3 columns or as many as fit the width, and scrolls (the mouse reaches it there). Hover shows the name, count, NPC value
  and FM value ("Snail Shell · 5x · NPC 5 · FM –"), and "not counted" for a consumable left out by step 0.
- Above the grid stays the total line ("240 items picked up").
- Compact mode keeps its one line ("240 items · Snail Shell").
- Build it as one WPF control (`DropGrid`) that takes the `DropLine`s, an icon lookup and a mode (overlay:
  fixed size, shrinking, "+N" after 20; window: everything, scrolling). Cell size follows the overlay's font
  size setting.

**Tests:** the overlay layout for 0, 1, 3, 4, 12, 13, 20, 21 and 40 items (columns, rows, icon size, "+N"); the
window shows all 40; a count of 1 shows no label; a missing icon falls back to letters.

## Step 10: Free Market prices next to NPC prices

### 10a. Prepare the app (no source needed yet)

- **Keep all Free Market plumbing** (`ItemPrice.FreeMarketPrice`, `DropLine.FreeMarketValue`, `ItemsFmValue`).
- **Key prices by game item id** with the name as fallback. Game data gives every item an id, and maplefm.gg
  uses the same ids (it shows maplestory.io's `MCW` icons), so FM sources and NPC prices meet on the id.
- **An FM price has a source and a date:** `FmPrice(ItemId, Price, Source, AsOf, Samples?)`. Prices older than a
  setting (default 14 days) count as unknown. Hover shows "FM 12,000 · maplefm.gg · 2 days ago".
- **Sources behind one interface** (`IFreeMarketSource`: get prices for a set of item ids). The first source is
  **typed in by the player**: an FM field on the Prices tab and an `FmPrice` column in the price CSV
  (`PriceSource.Manual`). Each online source is added only once its owner allows it, with its host in
  `AllowedHosts`, its own pacing and a cache. A typed price wins over any online one.

### 10b. Choosing NPC or FM: per category

Each item is valued in profit at what an NPC pays or at what it fetches on the FM. That choice is made **per
category** (decided 2026-12-04), from game data's `typeInfo`. A small table on the Prices tab, each row NPC, FM
or Best (FM when it pays more than NPC):

| Category | Default |
|---|---|
| Equip | Best |
| Use: scrolls (`Armor Scroll`, `Weapon Scroll`, `Special Scroll`) | Best |
| Use: potions and food | NPC |
| Use: other (arrows, throwing stars, return scrolls, …) | NPC |
| Etc | NPC |
| Set-up | NPC |

- An item game data doesn't know (no category) is valued at NPC.
- With FM chosen and no FM price known, the item falls back to NPC and Profit says "N at NPC (no FM price)".
- `ProfitStats` gets `DropsValue` (by these rules) next to `DropsNpcValue` and `DropsFreeMarketValue`; Profit
  uses `DropsValue`. The overlay shows "Drops 12k (NPC 4k · FM 15k)" when both are known.
- **The map list and goals** (`PriceOption`) follow the same table; their own NPC / FM / Best option goes.
- Saved sessions store `ItemsValue` (by the table then) per map line, next to the NPC and FM totals.

### 10c. Sources to explore

1. **cozy.markets: built (2026-12-05).** Approved; Data API at `https://cozy.markets/trade-api/dev/v1`
   (docs: cozy.markets/developers). `GET /usual-prices?world=zenith|windia` with `Authorization: Bearer cozy_…` gives
   every item's usual price in one file (with `game_id`, the game's item id), made every 6 hours (00, 06, 12,
   18 UTC), with an ETag. 60 requests a minute per key. Rules: keep the key private (not in an app people
   download or a public repo: each player enters their own), don't resell the data, credit "Prices from Cozy
   Markets" if you can. Also `/trends` and `/items/{id}` (30 days of history), not used yet.
2. **maplefm.gg** ("Club FM", a live FM price board for Classic): robots.txt allows the price pages, the
   account and API calls live on `api.maplefm.gg`, and the site has a Terms page. Same item ids as game data.
   Read its terms and ask for API access, as with cozy.markets.
3. **meowdb (NiaDB):** player-reported FM prices (`/msclassic/price-check`, `/msclassic/free-market`, 14-day
   medians). If NiaDB answers, ask about FM data specifically.
4. **Read from the game:** an in-game FM search or shop window, read with OCR while the player browses. Find out
   what the game shows first.
5. **henesys.gg and meso.watch:** their terms don't allow automated access. At most a link that opens an item's
   page in the player's own browser.

Write down what each turns up here before building a source.

## Order

0 (on its own, first) → 1 → 2 → 3 → 4 and 5 → 9 (needs icons from 3) → 6 → 8 → 7. 10a and 10b can go any
time after 3; a 10c source once one says yes. Rebuild the release after 0, 4, 5, 9, 6 and 8, and tell the player
what to check. Before step 8: ask the player for a session with diagnostics on and a grocer visit in each
screen mode (the `shop-window` frames).

## Decisions (2026-12-04)

1. **Free Market prices:** keep them and prepare for them (10a, 10b); sources to explore in 10c. The player
   applied at cozy.markets.
2. **The monster CSV:** remove it (step 4).
3. **NiaDB:** keep the permission request open, for Free Market prices (step 7).
4. **No note to maplestory.io's operator.** Keep the pacing and caching of steps 1–3 so the app stays light on
   the API.
5. **Potion buy prices:** read the shop window (step 8). The CSV with buy prices only is the fallback.
6. **Drops grid:** the overlay has no scrollbar and no turning pages. It shrinks at 13 items and shows "+N" after
   20. The stats window and main window show everything and scroll (step 9).
7. **NPC or FM:** per category, with the defaults in 10b.
