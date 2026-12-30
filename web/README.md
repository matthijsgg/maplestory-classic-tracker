# Shared data website

The public site for MapleTracker's shared data: where to train and what drops where, from what players chose to share.
Angular 22.3 (standalone components, signals, zoneless, lazy routes), no UI or chart library. It only reads static files
under `/data/v1/` ([CONTRACT.md §4](../docs/shared-data/CONTRACT.md)); a page view never touches the database.

## Run

```sh
npm install
npm run fixture                 # write the hand-made fixture to fixture/ and copy it into public/ (deterministic)
npm start                       # http://localhost:4200, reads public/data/v1/
npm test                        # unit tests (Vitest, Angular's default runner)
```

## Build

```sh
npm run build
```

Output: `dist/web/browser/`, with `public/`'s `data/v1/` and `img/` inside. `npm run site` in `server/` copies it into the
Worker's static assets folder (`server/public/`); see [LOCAL-RUN.md](../docs/shared-data/LOCAL-RUN.md). The Worker must answer unknown paths without a file extension with
`index.html` (single-page app), and serve `/data/v1/*.json` as `application/json`: a missing data file that comes back
as HTML is treated as "not enough data yet".

Budget: the initial download is checked by `ng build` (error above 300 kB raw; 278 kB raw, about 76 kB gzipped
today; the title font is a separate 16 kB file). Every page
is its own lazy chunk of 1–5 kB gzipped.

## Data

- `public/data/v1/` and `public/img/` are **not in git** (`.gitignore`): the site serves whatever is there, the fixture
  or the aggregator's output (dummy or real data, maplestory.io art). Fill them with `npm run fixture`, or with
  `MapleTracker.Aggregate run --out web/public/data/v1` (icons go to `public/img/`, private lists to `aggregate-private/`).
- `fixture/`: the hand-made set made by `scripts/make-fixture.mjs` (CONTRACT §6): 8 maps, 8 monsters, 21 items, levels
  10–55 (55 with approximate EXP), 9 jobs, and placeholder discs for most icons (a few left out on purpose; a missing
  picture shows nothing). `node scripts/make-fixture.mjs --copy` copies it into `public/` again without rewriting it.
  A `.fixture` file marks the copies; the aggregator replaces such a folder whole.
- `src/app/data/contract.ts`: the TypeScript shapes of §4. Change CONTRACT.md first, then this file.
- `src/app/data/data.service.ts`: fetches a file once per page load and keeps it in memory.

## Pages

| Path | Question (the page title) | Shows |
|---|---|---|
| `/` | Where should I train? | Filters: level band, class (all / group / job), solo or party. Maps ranked by EXP an hour (or profit), a bar with the middle half of players, kills an hour, players and hours. |
| `/route` | How do I get from level *X* to *Y* fastest? | Filters: levels from–to (the end defaults to the next job advancement: 10, 30, 70), class, solo or party. Headline "≈ 31 h from level 35 to 70" (or "for the levels we have data on"); one tall bar split into the steps' hours (one hue, grey on few players, LV boxes under each start); a table of steps: levels, best map (by median EXP an hour in that band for that class, else its group, else all classes, marked), EXP an hour, time. Levels without data say so and count in no total. Computed in the browser (`pages/route/route.logic.ts`) from `training.json` and `meta.expTable`. |
| `/maps/:key` | What is *map* like? | Its monsters on one line, potion cost an hour on the facts line; EXP an hour by level band (dots with ranges, table view behind a click) with one line on party vs solo under it; what drops there an hour. |
| `/monsters` | Which monster do you want to know about? | Searchable list, lowest level first or by EXP per 1,000 HP (game data), optionally near a level (±5), with its most common drops. |
| `/monsters/:key` | What does *monster* drop? | Level, HP, EXP, kills; mesos and value per kill; drop table with "1 in N", range, NPC price, players. |
| `/items` | Which item are you looking for? | Searchable list (name, kind) with the best chance anywhere. |
| `/items/:key` | Where do I get *item*? | Monsters by chance (table); maps by pickups an hour (bars). |
| `/about` | Where do these numbers come from? | What is shared and what never is, how numbers are made, opting in and deleting, licence, data date. |

The header has one search box over maps, monsters and items; the footer shows the data date and game data build.

## Design rules

From [SHARED-DATA-PLAN.md §8](../docs/SHARED-DATA-PLAN.md), in order of importance:

1. **Easy to read.** One question per page, as its title. Plain units: "1 in 25", not 4%; "152k" EXP an hour; "1 every
   3.7 h" for rare drops; "≈" where a number is probably off. All formatting lives in `src/app/data/format.ts`.
2. **Few things per page.** At most one chart, one table and three filters. Secondary numbers sit behind a "show as a
   table" click or on the next page.
3. **Every number shows what it rests on** ("16 players · 72 h"). Rows on fewer than 5 players are grey; cells under
   the threshold say "not enough data yet", and an empty view suggests a broader one.
4. **Ranges, not only medians**: a light band over the middle half of players; drop chances with their 95% range.
5. **Filters live in the URL** (`/?level=35&job=spearman&party=party&rank=profit`, `/route?from=35&to=50`,
   `/monsters?level=30&sort=exp-hp`); defaults are left out. A route's end follows its start until chosen.
6. **The same chart types everywhere**, hand-written: a horizontal bar on a shared zero-based scale (with an
   optional range band), dots with ranges over level bands, and on `/route` one tall segmented bar (a whole split into
   its steps, dataviz "tall segmented bar"; no text on the blocks, as white on the series blue is under 4.5:1). One series colour (the dataviz palette's slot 1, with
   its own dark-mode step), recessive hairline grid, hover and keyboard tooltips, a table view for every chart.
7. **Light and dark** follow the system setting; **phones** get the same pages with fewer columns.
8. **A MapleStory-like world that never costs readability.** Tokens in `src/styles/_tokens.scss` (CSS custom
   properties, light and night), SCSS-only values in `_theme.scss`, the sky, clouds, stars and hills (drawn here, no
   game art) in `_scenery.scss`. Each page is one game window: grey-blue frame, title strip with the page question in
   white outlined letters, light panel inside. Header: the dark status bar with our own maple leaf; nav and two-way
   choices are the game's tabs (chosen = red); "show as a table" is a blue pill; levels are `<app-lv>` (LV. + orange
   box); pictures sit in inventory slots; chart tooltips are the game's dark item tooltip; the footer is a
   quest-helper panel. Titles use Fredoka 600 (SIL OFL 1.1, `public/fonts/`, latin woff2, `font-display: swap`);
   body and numbers stay in the system font with tabular figures. Nothing moves. Every text pair is at least 4.5:1
   and every chart mark 3:1 in both modes, at the lightest stop of any gradient (title on frame 4.6 / 6.9 dark;
   white on red tab 4.7; table numbers 16 / 15.8; secondary text 6.5 / 8.0; series mark 4.1 / 5.2; grey mark
   3.3 / 3.9).
9. **Accessible**: native `<select>` and radio inputs with labels, a combobox search with arrow keys, visible focus,
   skip link, captions on tables.
