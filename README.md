# DPS Check Buddy

An early standalone Dalamud combat meter. It does not require ACT and keeps
combat data on your computer. Open or close it with `/dpsbuddy`.

## Install in Dalamud

1. Open Dalamud Settings and find **Custom Plugin Repositories** under
   **Experimental**.
2. Add `https://raw.githubusercontent.com/BubbaCodes/DPSCheckBuddy/main/repo.json`
   and save your settings.
3. Open the plugin installer, find **DPS Check Buddy**, and install it. Use
   `/dpsbuddy` to open the window.

This is an early prototype and has not been validated in-game. Review the
limitations below before using its results.

## Using the window

The **Encounter** section shows the current meter and reset button. Entries are
numbered in damage order, with a class/job icon when available; your own row is
highlighted and marked **(You)**. Open **Settings** to change pet tracking,
background opacity, or your row's highlight color and transparency, then
collapse it to leave the encounter visible. **Saved encounters** lets you
expand past encounter summaries. **Tracking details** contains source status and
measurement notes; important warnings remain visible when it is collapsed.

## Local development testing

Build the project with the Dalamud development assemblies installed. In Dalamud Settings >
Experimental > Dev Plugin Locations, add the full path to
`bin\Release\DPSCheckBuddy.dll`, then enable it in the plugin installer.
Use `/dpsbuddy` to open the window.

## What it measures

The meter is intended for PvE, including solo play, dungeons, trials, raids,
alliance content and open-world encounters. The window shows damage, DPS,
healing and HPS for you, current party members, and alliance members exposed by
Dalamud. It includes direct effects and individually attributed damage-over-time
(DoT) and healing-over-time (HoT) ticks. Healing is the raw amount, including
overhealing; healing is only recorded while in combat. Players outside your
party or alliance are not individually tracked.

Tracking is disabled in PvP territories, including the Wolves' Den, and while
the territory is unknown. A zone change clears the current encounter and
discards events queued in the previous zone. The window shows when tracking is
paused.

The game may combine multiple periodic effects without identifying their sources.
During an active encounter, combined ticks appear in a separate **Unattributed
ticks** row rather than being assigned to a player. Combined damage may include
other nearby players, so it is not necessarily party or alliance damage. Combined
healing is shown only for party or alliance targets. Ticks alone do not start an
encounter.

**Include pets** is off by default. When enabled, future events from pets with a
known party or alliance owner appear on separate rows. Changing it does not recalculate
existing rows; reset the encounter to start fresh. The background is transparent
by default; use **Background opacity** to change it.

After 15 seconds without a recorded event, the next attributed event starts a new
encounter; **Reset encounter** clears it manually. DPS and HPS use the time
between the first and last recorded event, with a one-second minimum.

The latest 50 encounters are automatically saved locally when they end, are
reset, the zone changes, or the plugin unloads. Saved summaries include player
names, jobs, damage, healing, and unattributed totals, not a detailed event log.
They are stored in `encounter-history.json` in the plugin's configuration
directory and are not uploaded by the plugin. Storage errors appear in the
window; a corrupt history file is preserved rather than overwritten.

**Early prototype:** some sources and attribution are missing. Totals are
incomplete and must not be compared as equivalent to ACT or FF Logs. Action
effects are not paired with damage resolution, so ghosted hits may be counted.
Unlike FF Logs' effective healing view, this meter includes overheal and does
not count shields. Encounter gaps can split fights, including during downtime.
It has not yet been validated in-game. The game data hooks may need updating
after a game patch; errors in the window indicate when a source could not start.

Be considerate of other players and follow game rules. Do not use damage data
to harass anyone.
