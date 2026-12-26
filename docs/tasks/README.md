# Task briefs

One brief per agent. Each can be handed over on its own: "do docs/tasks/01-percent-only-exp.md".

| # | Task | Can start | Shares files with |
|---|---|---|---|
| [01](01-percent-only-exp.md) | EXP from level 57, where the bar shows only a percentage | now | 02 (`TrackerEngine`), 05 (`TrackerSession`) |
| [02](02-undo-the-stretch.md) | Stretched windows: undo the stretch exactly, and more window shapes | now | 01 (`TrackerEngine`) |
| [03](03-ui-size-and-filter.md) | UI Size "Ideal" and "Filter Applied": recognise and handle | after 02 | 02 |
| [04](04-hud-item-hover.md) | Item names and prices on hover, in the HUD | now | none |
| [05](05-drop-evidence.md) | Drop rates: collect locally, in a form that can be shared | now | 01 (`TrackerSession`) |
| [06](06-drop-sharing.md) | Drop rates: sharing among players | after 05 and the owner's decisions | 05 |

The party stats have their own plan, with tasks P1–P5: [PARTY-STATS-PLAN.md](../PARTY-STATS-PLAN.md).

Order that avoids conflicts: **01, 02, 04 and P1 together; then 05, 03 and P2; then the rest.** 01 and 02 both touch
`TrackerEngine.cs`, in different places: merge 01 first.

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
dotnet test tests/MapleTracker.Core.Tests                                        # 684 passed
dotnet test tests/MapleTracker.Vision.Tests -p:EnableWindowsTargeting=true       # 241 passed
dotnet build src/MapleTracker.App -p:EnableWindowsTargeting=true                 # builds; cannot run
```

`samples/` is git-ignored, so tests on real screenshots do nothing there. They, the app's windows and screen capture need the
owner's Windows PC.
