# DPS Check Buddy

![DPS Check Buddy plugin icon](icon.png)

DPS Check Buddy is a Dalamud plugin that shows damage and healing for you, your party, and your alliance in PvE content. It runs entirely inside the game, with no ACT required.

> **Early prototype:** it has not been validated in a live game yet, and totals are incomplete. Do not treat them as equal to ACT or FF Logs.

## Install in-game

1. In-game, enter `/xlsettings` and open the **Experimental** tab.
2. Under **Custom Plugin Repositories**, paste this URL into an empty row:
   `https://raw.githubusercontent.com/BubbaCodes/DPSCheckBuddy/main/repo.json`
3. Click **+**, enable the repository, then click **Save and Close**.
4. Enter `/xlplugins`, search for **DPS Check Buddy**, and click **Install**.
5. Enter `/dpsbuddy` to open or close the window.

## Using the window

- **Settings** lets you control automatic window opening when entering a PvE battle duty (on by default) and closing when leaving a duty (off by default), turn pet tracking on or off (off by default), set the encounter gap in seconds, change the background opacity (transparent by default), and pick your row's highlight color. Gold Saucer games, races, PvP, and other non-battle duty categories do not automatically open it. You can close the window during a duty without it reopening until the next duty entry, or reopen it outside a duty after it closes. Collapse Settings to leave only the encounter visible.
- **Saved encounters** lists your latest 50 encounters with the duty and boss/enemy names, date, and duration. Expand one to see players, damage, DPS, healing, and HPS in separate columns, with your row highlighted. It uses the same highlight color as the current encounter.
- **Tracking details** shows data source status and measurement notes. Important warnings stay visible when it is collapsed.
- **Encounter** shows the current fight's duty and boss/enemy names, deaths, and possible causes, plus rank, class/job icon, player name, damage, DPS, healing, and HPS. Your own row is highlighted and marked **(You)**. **Reset encounter** clears it.

## What it tracks

- PvE content, including solo play, dungeons, trials, raids, alliance raids, and open-world fights. PvP, including the Wolves' Den, is paused.
- You, your party, and your alliance. Players outside them are not tracked.
- Direct damage and healing, plus damage-over-time and healing-over-time ticks that the game attributes to a player.
- Pets only when **Include pets** is on and their owner is in your party or alliance. Changing it affects future events only; reset the encounter to start fresh.

A new encounter starts after the configured gap without a recorded event (15 seconds by default). Enter a positive whole number in **Settings**; changes apply immediately, including to the current encounter. DPS and HPS use the time between the first and last recorded event, with a one-second minimum. A zone change clears the current encounter.

## Saved encounters and privacy

Encounters are saved automatically when they end, are reset, the zone changes, or the plugin unloads. Only the latest 50 are kept.

Saved summaries include the duty name when available, a boss/enemy name, encounter date (when the first event was recorded), duration (from the first to last recorded event, with a one-second minimum), player names, jobs, damage, healing, deaths, and unattributed totals. Deaths include the last detected enemy damage action within five seconds as a possible cause; delayed damage, periodic effects, simultaneous hits, and missing events can make it inaccurate or unknown. Older summaries do not contain death information. The boss/enemy name is a best-effort selection of the highest-maximum-HP enemy damaged by tracked players or included pets; it may identify an ordinary enemy or an add instead of a boss. When no enemy can be identified, or for older summaries, it shows **Unknown**. Encounters outside a duty and older summaries without a recorded duty name display **Unknown duty**. They are stored in `encounter-history.json` in the plugin's configuration folder, and the plugin does not upload them. If saving fails, the window shows an error. A damaged history file is kept rather than overwritten.

Newly saved summaries remember which row was yours. For older summaries, your row is highlighted when its name matches your currently logged-in character; it may not be identifiable after a name change.

## Known limitations

- The game can combine several periodic effects without naming their sources. Those ticks appear in a separate **Unattributed ticks** row and may include nearby players outside your group.
- Healing includes overheal, and shields are not counted.
- Hits that never resolve may still be counted, and a long gap in a fight can split it into two encounters.
- A game patch may break the game data hooks. If that happens, the window shows an error and the details are in `/xllog`.

Be considerate of other players and follow the game's rules. Do not use damage data to harass anyone.

## Developing

Build with the Dalamud development assemblies installed. In `/xlsettings` > **Experimental** > **Dev Plugin Locations**, add the full path to `bin\Release\DPSCheckBuddy.dll`, then enable it in `/xlplugins`.
