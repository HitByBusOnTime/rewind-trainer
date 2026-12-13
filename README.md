# Rewind Trainer

## ⬇️ [Click here to download the game](https://github.com/HitByBusOnTime/rewind-trainer/releases/latest/download/RewindTrainer-win-x64.zip)

Unzip it and double-click `Rewind Trainer.exe`. **Don't use "Source code" or the green "Code" button.** Those are only the code, with no game in them.

The first time, Windows may say "Windows protected your PC": click **More info**, then **Run anyway**. It warns about every downloaded program that isn't signed with a paid certificate. Updates installed from inside the game don't get the warning.

---


An unofficial, offline rhythm game practice build with extra practice mods. It is a modified version of the open-source osu!(lazer) client.

**This project is not made by, affiliated with or endorsed by ppy Pty Ltd or osu!.** "osu!" and "ppy" are trademarks of their owners, and are only used here to say what this software is based on. Please don't report problems with this build to the osu! team.

## The mods

There are four, all in the Difficulty Reduction column of the mod menu. Only one can be on at a time.

They work in all four modes: osu!, osu!taiko, osu!catch and osu!mania. In each mode they follow that mode's own scoring, so bonuses like swells and bananas never rewind, and in catch tiny droplets only rewind with Rewind on Not SS. In taiko a drumroll counts as missed if you hit less than half its ticks, which you can change or turn off in the mod's settings. In mania, pressing a key when there's no note to hit in that column also rewinds (not before the first note, after the last, or in breaks); turn it off with "Rewind on stray presses". Holding a key more than 0.3 s after a normal note (change it with "Normal note hold limit"), or letting go of a long note more than 0.1 s late, rewinds too, and so does pressing a chord's notes more than 60 ms apart (long notes ending together have to be let go of within 90 ms; change it with "Chord limit"), and so does pressing notes that aren't a chord at the same moment (within 20 ms of each other, "Rewind on notes pressed together"); turn it off with "Rewind on held keys".

- **Rewind on Miss (RW):** a miss rewinds to half a second before it.
- **Rewind on Not SS (RS):** a 100, a 50, a miss or anything else that would cost an SS rewinds to half a second before it.
- **Rewind Overload on Miss (RO)** and **Rewind Overload on Not SS (OS):** the same two, but they also keep the map as hard as you can handle:
  - **Stuck spots slow down.** Five rewinds at the same spot and it repeats slower, at a speed worked out from how far you get in it. Every clean pass goes faster, and after two clean passes in a row at full speed the map goes on. Full speed is the speed the map plays at for you, whether that's 80% or 140%.
  - **The map follows your speed, faster or slower than normal.** The first play of a map starts at normal speed. It goes up a little with every note you hit, and down when you miss or your timing gets shaky, to where you'd miss about once in 30 notes. It works the same above and below 100%. It won't go over your top speed, the fastest you've kept up for 30 notes in a row, unless you go on at that for long without a miss. The next time you play the map it starts at your speed, which can be below 100%. The pitch of the song stays the same, and the speed shows in the ring after a rewind.

  Everything about this can be changed in the mod's settings: how many rewinds, how many clean passes, how hard the speed pushes you, or always playing at normal speed. Whether it teaches you faster than the normal rewind isn't known yet.

A rewind plays backwards, pauses briefly so you can place your cursor, then resumes with a flash. It never lands inside a slider, spinner, hold note or drumroll, and the next object always gets some warning, so a rewind can go back further than half a second. In a non-stop stream it uses the biggest gap it can find, which can be short. Circles you already hit or missed before where it lands don't show up again. You can't fail with these mods on.

The number of rewinds is saved with each score and shows on the results screen and in the song list's scores (REWINDS).

The rewind distance, animation length and pause can be changed in each mod's settings.

**Overlap Colours (OC)** for osu!, in the Fun column, gives circles that overlap different colours, along with their shrinking rings, so you can see which ring belongs to which circle. The colours are always the same ones, whatever your skin or the map's skin says: blue when nothing overlaps, then yellow, pink, green, purple and white.

There's also **Column Colours (CC)** for osu!mania, in the Fun column of the mod menu. Every key gets its own colour, the same at any key count and with any skin or map skin: A red, S orange, D yellow, F green, Space white, J cyan, K blue, L purple, ; pink (by the game's default keys). With classic-style skins, notes are drawn as plain bars of that colour.

Other things this build adds:

- **Your mods are remembered, for each mode on its own.** osu!, taiko, catch and mania each keep the mods you picked there, with their settings: switch to mania and your mania mods come back, switch to osu! and your osu! mods do. They are still selected the next time you open the game.
- **Your map is remembered, for each mode on its own.** Each mode keeps the map you last selected there: switch to mania and your mania map comes back, switch to osu! and your osu! map does. After a restart the song list opens on it instead of a random map.
- **No waiting.** Long intros and breaks are skipped by themselves, stopping a second before the next note like the Skip button does, and the results come up right after the last note even if the map's storyboard goes on. Turn it off with "Skip intros, breaks and outros by itself" in Settings, Gameplay.
- **Your search stays.** Song select keeps what you searched when you press Esc or close the game, and each mode keeps its own: "galaxy" in osu! and "ever green" in mania stay put when you switch between them. Turn it off with "Keep each mode's search" in Settings, User Interface.
- **Maps can't play over your skin's sounds.** With "Beatmap hitsounds" off (Settings, Gameplay, Beatmap), a map's storyboard sounds are off too, in every mode, so only your skin's hitsounds play.
- **Star folders you can jump between.** When the song list is grouped (for example by difficulty), small labels at the top of the list show the folder above, the one you're in and the one below. Click one to jump there. Shift+Left and Shift+Right do the same. Converted maps (an osu! map played in mania, say) go into folders by their stars in the mode you're playing; the first time, those are worked out in the background.
- **Middle-click a map** in the song list to search for its name.
- **Song select reopens on the map you left** when you open the game again.
- **No Perfect or Good in mania.** A hit that would be a Perfect counts as a 300 (Great), and a Good as a 100 (Ok), like osu!. No judgement pops up at all, not even MISS.
- **No judgement pop-ups in osu! and taiko either.** No 300 / 100 / 50 / miss over the circles, and no GREAT / GOOD / MISS in taiko (the drum still flashes when you hit). Scoring is the same as ever. Catch never shows them.
- **Fast edit** (Left Alt, or change it in Settings > Input > In Game). Pressed during a song, it opens the editor on a new difficulty: an exact copy of the one you're playing (in the mode you're playing, so a convert becomes that mode's notes), with everything more than 2% of the map before that point removed, and the editor at that point. Leaving the editor takes you back to the song list with your new difficulty selected.
- **Maps you've made your own version of are marked.** The difficulty you made an edit of (like "Easy" for "Easy (fast edit)" or "Easy (copy)") shows **HAS YOUR MAP**, and your edit shows **FROM Easy** in the same colour, with how far into Easy it starts, like **FROM Easy · 40%** (an edit of an edit still counts from Easy). Each pair gets its own colour, so you can match them even when they're in different star folders. An edit renamed to something else can't be traced back, so it isn't marked.

## Install (Windows 64-bit)

1. Download the game with the link at the top of this page and unzip it anywhere.
2. Open the folder and double-click `Rewind Trainer.exe`. Windows may warn you because the program isn't signed. Leave the `game` folder next to it.
3. If you have osu!(lazer) on this computer, your settings, key bindings, skins, beatmaps and scores are copied across the first time you open it. Close osu! first. To add more later, drag `.osz` beatmap files and `.osk` skin files onto the window.

Your data is kept in `%APPDATA%\rewind-trainer`. The first-time copy only reads your osu! folder and never changes it, your login isn't copied, and nothing leaves your computer. How each play with a rewind mod went (misses, speeds and timing) is kept in `practice-log.jsonl` in that folder, which is how Rewind Overload knows how fast you played a map last time. You can delete it. Beatmaps and skins are linked rather than duplicated, so they take almost no extra disk space. After that the two are separate: changes in one don't appear in the other.

## What this build leaves out

- **No online features.** It has no login, leaderboards, multiplayer, beatmap downloads, error reporting or osu! updates, and it doesn't connect to the osu! servers. It only asks GitHub whether a new Rewind Trainer is out. Scores are only saved on your computer. Parts of the interface still show these features, but they don't work.
- **New versions update themselves.** From v1.15 on, `Rewind Trainer.exe` checks for a new version when you start it and offers to install it. Your settings, maps, skins and scores stay. Say no and it won't ask about that version again.
- **Different fonts.** Everything uses Inter, because the original Torus and Venera fonts need a commercial licence to distribute. The packaged build has them removed.

Some interface text and game resources still mention osu!.

## Build from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```
powershell -ExecutionPolicy Bypass -File Tools/Package.ps1
```

This makes the download next to the repository folder. Use it if you share a build, because it removes the commercially licensed fonts. The mods are in `osu.Game.Rulesets.Osu/Mods/OsuModRewind.cs`.

## Licences

This software is free and must stay non-commercial, because it includes the game resources below. In the download, the licence files are in the `game` folder.

| Part | Licence | Where |
|---|---|---|
| Code, based on [ppy/osu](https://github.com/ppy/osu) and [ppy/osu-framework](https://github.com/ppy/osu-framework) | MIT, Copyright (c) ppy Pty Ltd | `LICENCE` |
| Game resources from [ppy/osu-resources](https://github.com/ppy/osu-resources), modified by removing fonts | CC BY-NC 4.0, Copyright (c) ppy Pty Ltd | `licences/osu-resources-CC-BY-NC-4.0.md` |
| Inter font | SIL Open Font License 1.1, Copyright 2016-2019 The Inter Project Authors | `licences/Inter-OFL.txt` |
| Noto font | Apache License 2.0 | `licences/Noto-LICENSE.txt` |

These changes were made to the original client: the rewind mods, online features turned off, a new name and logo, a changed intro and a font swap. The commit history has the details.

The software and resources come with no warranty, as described in their licences. Other libraries it uses are under their own licences, listed by their packages.
