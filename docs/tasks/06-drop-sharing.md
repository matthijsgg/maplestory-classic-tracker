# 06: Sharing drop rates among players

**Don't start before task 05 is in and the owner has answered the questions at the end.**

## The promise that changes

The README says "It never uploads anything", `GatedHttpClient` can only GET, and tests enforce it. Sharing ends that, so the new
promise has to be as clear: *off unless you switch it on; you can see every byte first; nothing about you or other players.*

## Design

1. **Opt-in**, off by default, asked at most once, after enough has been collected to show. The switch sits next to a preview of the next upload as
   it will be sent. Turning it off stops at once; "Delete what I shared" removes it on the server.
2. **What goes out**: the records of task 05 and a random install ID (not derived from the PC or character). Nothing else.
   The sender builds its body from an explicit list of fields, and a test fails when the record has a field that isn't on the list.
3. **Client**: a separate `DropShareClient`, one host, one path, POST only, max size, HTTPS. `GatedHttpClient` stays GET-only.
   Once per session at the end, never while playing. Failed uploads wait in a queue for the next session.
4. **Server**: refuses unknown fields and checks everything itself. Rules proven elsewhere (leafline's `backend/drops/README.md`, MIT; beanguri's server, MIT):
   - reject the impossible: pickups without kills, more than one of an item per kill beyond a small slack, over 2 kills a second, over a day long;
   - each stretch ID once; rate limits on a daily-changing hash of the IP, and never store the IP;
   - an item shows only from 3 or more players on more than one day; new installs count for less until they have a history;
   - limit one player's share of the total, so a single farmer can't set the rate.
5. **Combining**: add up pickups and kills per monster and item, with the interval, separately per game data version. Compare players: if one differs far
   more than chance allows, hold it for review.
6. **Back to players**: one JSON file with totals only, fetched like the Free Market prices (GET, cached). It can replace the
   v83 guesses in `DropTable` where the evidence is strong enough.

**Tests:** nothing is sent with the switch off (every code path); preview equals body; field list; the network tests extended with exactly this one host and
path; server rules, including a flood of fake reports.

## Questions for the owner

1. **Whose pool?** Run our own server (Cloudflare Worker + D1 free plan is what leafline uses), or ask leafline to accept our records.
   They already run an opt-in pool with public totals (CC BY-SA 4.0). One shared pool fills faster; our own keeps our stricter rules
   (single-monster evidence, kills per monster). Suggested: own schema first, then ask leafline.
2. **Licence** of the shared data, to be shown before opting in.
3. **Who** handles deletion requests and the review queue?
