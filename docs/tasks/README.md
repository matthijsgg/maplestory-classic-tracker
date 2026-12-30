# Task briefs

One brief per agent. Each can be handed over on its own: "do docs/tasks/01-percent-only-exp.md".

| # | Task | Can start | Shares files with |
|---|---|---|---|
| [01](01-percent-only-exp.md) | EXP from level 57, where the bar shows only a percentage | **done**; a real level 57+ bar still to be checked | |
| [02](02-undo-the-stretch.md) | Stretched windows: undo the stretch exactly, and more window shapes | **done**; the owner's own window still to be checked | |
| [03](03-ui-size-and-filter.md) | UI Size "Ideal" and "Filter Applied": recognise and handle | **done**; screenshots of "Ideal" and "Filter Applied" still needed to confirm | |
| [04](04-hud-item-hover.md) | Item names and prices on hover, in the HUD | **done**; to be tried on Windows | |
| 05 | Drop rates, collected locally: **done** in pull request #39 (`DropLog`, `DropRates`) | | |
| [06](06-drop-sharing.md) | Drop rates: sharing among players | superseded by [SHARED-DATA-PLAN.md](../SHARED-DATA-PLAN.md) | |
| S-A | Shared data: ingest Worker + D1 (`server/`) | **done** on localhost (`DEV_SEED` for seeding); not deployed | none |
| S-B | Shared data: dummy data + aggregator (`tools/MapleTracker.Aggregate`) | **done**; `--from` the local Worker matches `--from-contributions` | none |
| S-C | Shared data: website (`web/`, Angular) | **done**; served by the local Worker with dummy data and real icons | none |
| S-D | Shared data: app opt-in, preview, queue, upload, job stamped | **done** against the local Worker (Debug); the Sharing tab not yet seen on Windows | `Core/Network`, settings window |
| S-E | Shared data: job reader (status bar, bound to the name in the same frame) | **done**; Swordsman/Fighter seen live, other jobs drawn only | `Vision/Readers`, `CharacterBook` |
| S-F | Shared data: the app downloads the totals (drop names, rates beside yours, "You vs everyone") | **done** against the local Worker (Debug); the tabs not yet seen on Windows | `Core/Network`, `DropVocabulary`, Maps tab |
| | Run it all locally: [shared-data/LOCAL-RUN.md](../shared-data/LOCAL-RUN.md), `tools/run-local.ps1` | | |
| S-F | Shared data: go live (daily workflow, `review`, server headers, rule profiles for a small pool) | **ready**; the first deploy and GitHub settings wait on the owner: [shared-data/DEPLOY.md](../shared-data/DEPLOY.md) | `.github/workflows`, `server/`, `docs/shared-data` |
| [07](07-session-picture.md) | Share a session as a picture | **done**; to be tried on Windows | |
| [08](08-character-picture.md) | Recognise the player's character and save its picture | built; not yet seen collecting live in the game | |

The party stats have their own plan, with tasks P1–P5: [PARTY-STATS-PLAN.md](../PARTY-STATS-PLAN.md).

Party stats: P1 to P4 are done; names and figures are still to be checked in a real party. P5 (read levels from the party window, and ask the player to open it) is decided and waits for a screenshot of that window.

## Rules for every task

- Read the brief, then the files it names, before changing anything. Line numbers are from commit `8772f27`.
- Work in your own git worktree and branch; the person who launched you merges. No pull request unless asked.
- Never add input, hooks, process or memory access (`NoGameInteractionTests`). No new network host or method
  (`NetworkIsolationTests`, `GatedHttpClientTests`), except where a brief says so.
- A number the app isn't sure of is marked "≈" or left out. Never show a guess as a fact.
- Other players' names stay on this PC: not in logs, exports, diagnostics bundles or test data.
- Code copied from another project needs a licence that allows it, and its notice in the repo. `maple-helper` and `lupin`
  have no licence: ideas only.
- Update the README where behaviour changes. Add tests that fail before the change.
- Say in your report what you could not test.

## Building and testing without Windows

.NET 10 SDK: `apt-get install dotnet-sdk-10.0` (Ubuntu 24.04). On 2026-12-26 this passed on Linux:

```sh
dotnet test tests/MapleTracker.Core.Tests                                        # 829 passed
dotnet test tests/MapleTracker.Vision.Tests -p:EnableWindowsTargeting=true       # 285 passed
dotnet build src/MapleTracker.App -p:EnableWindowsTargeting=true                 # builds; cannot run
```

`samples/` is git-ignored, so tests on real screenshots do nothing there. They, the app's windows and screen capture need the
owner's Windows PC.
