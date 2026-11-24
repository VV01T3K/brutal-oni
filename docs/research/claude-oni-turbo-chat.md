# ONI Turbo Discussion (Claude Archive)

- **Source:** archived Claude conversation
- **Archived:** 2026-11-25
- **Embedded Report:** [claude-oni-turbo-phase-0-feasibility.md](./claude-oni-turbo-phase-0-feasibility.md)

*(Note: User attachments from the initial prompt were hidden by Claude's share snapshot.)*

---

## Claude

I'll run a Phase 0 research pass on this. It will check that each core project exists and works today, survey related work, and end with an independent view on whether the plan is worth pursuing.

I've finished the ONI Turbo Phase 0 feasibility report. Its main finding is that you shouldn't build a new engine. ONI Moono already runs Klei's unmodified DLLs on .NET 10 CoreCLR via BRUTAL, and its author reports a late-game colony going from about 11 to 136 fps at speed 3. Those are the author's own measurements; I didn't reproduce them. Moono raises frame rate but not the game's speed limit (3×), and it doesn't speed up the native C++ simulation.

Other findings:

- **No single U60 build supports all the tools.** Fast Track crashes on U60 (issue #753, still open), and the Salacious sim replacements only support build 744825. The only setup that works today is Moono, optionally with SimDLL_Rust.
- **Licences block forking.** Moono is "All rights reserved" and SimDLL_Rust shows no licence, so contribute to them rather than fork them. The MPL‑2.0 oni-sim-vanilla is the safer base if you ever modify the native sim.
- **Your premise needs one correction.** RimWorld's Waylith is Ludeon's own engine built on BRUTAL, not a BRUTAL demo, and Moono has nothing to do with it.

The report recommends a much smaller project than the nine-module plan: one Harmony mod plus, possibly later, one native sim fork. In order:

1. Build a harness that measures game-seconds per real second, not just fps.
2. Profile your own saves under Moono.
3. Add an optional 4–10× speed mode that scales the duplicant and critter "brain" updates to match.
4. Only work on the native sim if profiling shows it's the limit.

The report also includes a project-by-project verification table, a map of where Moono and Fast Track overlap or conflict, ranked bottlenecks and techniques, eight first experiments, a testing method, a risk register and six questions for you (game build, hardware, save size, mod list).

> **Attached Document:** [ONI Turbo Phase 0 Feasibility Report](./claude-oni-turbo-phase-0-feasibility.md)

---

## User

Isn't moon "sloped" with Claude, and I don't see anywhere the restrictive licence in the readme

---

## Claude

You're right on both points, but the second one doesn't change the conclusion.

**Yes, Moono is built with Claude.** The repo calls itself "artisanally crafted by Claude." It says the first prototype took about 5 days with agents, and the contributing section just says "Feel free to slop." The report mentions this near the end, in the licence section, but it should have been more prominent. Its speed numbers and "bit for bit" claims are the author's own and haven't been checked by anyone else, so the verify run (E6) and your own measurements (E1–E4) matter more than they first seemed.

**The licence line is there, just easy to miss.** The README's "License" section near the bottom says "All rights reserved." It also credits BRUTAL and points to NOTICE.txt and docs/LICENSING.md for the open-source parts. The repo has no LICENSE file and no licence in the sidebar, which may be why you didn't spot it. Even without that line, the result would be the same. Code on GitHub with no licence is all rights reserved by default. GitHub's terms let you view it and fork it on GitHub, but not modify or redistribute it.

For a private project that means:

- **Running Moono's releases is fine.**
- **Changing its code is a grey area,** even privately. Send changes upstream instead; the author invites that.
- **Your own work should be separate Harmony mods** that also run on the normal game. Any native sim fork should be based on oni-sim-vanilla, which is MPL-2.0.

I couldn't open the LICENSING.md doc (GitHub rate limit), so I haven't seen exactly what it says about the Moono code itself.

---

## User

I think I don't care about that license and no one will try to argue (it's 5 days worth of Claude goodness gracious and after all we will probably rewrite most of it either way or at least change the style)

---

## Claude

That's your call. For something kept private and never shared, the practical risk is low. Just keep the fork private and don't publish modified builds, because that's where it could become an issue.

The bigger practical point is that restyling or rewriting large parts of Moono makes it a hard fork. Moono releases almost daily and keeps up with Klei's game updates (U60 has had several builds in three weeks). Once your copy differs a lot, you can no longer pull in those fixes and would have to redo every game-update fix yourself. A few things keep that manageable:

- **Pin a Moono commit and a game build together**, and only move both on purpose.
- **Leave Moono's engine layer mostly alone.** Its Unity reimplementation is what breaks on game updates. Put your rewriting effort into the tweaks and the simulation, where the speed gains are.
- **Keep your changes as separate commits or patches on top of Moono**, not as edits spread across its files. Then rebasing onto a new Moono release stays possible.
- **Delay big style rewrites until measurements show which code matters.** The report's first experiment, measuring whether your saves already reach the full speed-3 rate, decides most of the plan.

To get started, I need your ONI build number (from Player.log), your OS and hardware, and whether your main save has one asteroid or several. With those I can set up the repo layout and write the game-speed measurement mod first.

---

## User

Can we also download done YouTubers saves to benchmark on them?

---

## Claude

Yes, and it's a good idea. Real colonies built by other players stress the game in ways a test colony you build yourself won't. There are several places to get them:

- **YouTubers' Patreons.** Some sell or share their series saves. For example, veequeue's Patreon lists Oxygen Not Included 300, 400 and 500 Days save files. Saves from one series at several cycle counts are good for watching how performance changes as a colony grows. [patreon](https://www.patreon.com/veequeue/sitemap)
- **Klei forum benchmark threads.** A Spaced Out benchmarking thread provides a shared save and tells you to disable all your mods first, download the benchmark save and copy it to your save game folder. That gives you a save other people have results for. [kleiforums](https://kleiforums.com/forums/topic/133992-benchmark-testing-of-spaced-out/)
- **Klei forum lag threads.** People attach saves when asking for help. One megabase thread includes the save "Save My Base.sav", from a player whose file had grown past 30 MB. Another player attached their stream base, saying it was becoming increasingly unplayable. They also posted versions with the debris swept and liquids mopped. Those make a ready-made test of one variable at a time. [kleientertainment](https://forums.kleientertainment.com/forums/topic/114307-lategame-megabase/) [kleientertainment](https://forums.kleientertainment.com/forums/topic/84726-big-base-low-fps-an-experiment-in-fixing-fps/)
- **Klei bug tracker reports.** Lag reports often have saves attached, e.g. SUPER DUPES.sav. One Linux report described a 1560 cycle save file that takes a full 58 seconds to load and 11 seconds to save, which would suit save and load testing if it's still downloadable. [kleientertainment](https://forums.kleientertainment.com/klei-bug-tracker/oni/game-keeps-lagging-r20944/) [kleientertainment](https://forums.kleientertainment.com/klei-bug-tracker/oni/i-love-oxygen-not-included-r25486/)
- **Performance mod projects.** The research report mentions KeringFa's SimDLL_Rust repo, which has a test save release ("testdata-ice-city"). Moono's issue #105 discusses a 12-asteroid save.

Some practical points:

- **You'll need to download them yourself.** My workspace can't reach the Klei forums or Patreon, so download the files and attach them here.
- **Old saves get upgraded.** Loading an old save in U60 converts it, so keep the original files read-only and benchmark from copies.
- **Check DLCs and mods.** A save built with the Spaced Out DLC or with mods may not load in a different setup. For each save, note the DLCs, the mods and the build it came from.
- **Use the files privately.** Paid Patreon saves especially shouldn't be redistributed.

A good starting set is about five saves: early game, mid game, a single-asteroid megabase, a many-asteroid Spaced Out colony, and one with lots of debris and critters.
