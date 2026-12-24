# Rewind Trainer

## ⬇️ [Click here to download the game](https://github.com/HitByBusOnTime/rewind-trainer/releases/latest/download/RewindTrainer-win-x64.zip)

Unzip it and double-click `Rewind Trainer.exe`. **Don't use "Source code" or the green "Code" button.** Those are only the code, with no game in them.

The first time, Windows may say "Windows protected your PC": click **More info**, then **Run anyway**. It warns about every downloaded program that isn't signed with a paid certificate. Updates installed from inside the game don't get the warning.

---


An unofficial, offline rhythm game practice build with extra practice mods. It is a modified version of the open-source osu!(lazer) client.

**This project is not made by, affiliated with or endorsed by ppy Pty Ltd or osu!.** "osu!" and "ppy" are trademarks of their owners, and are only used here to say what this software is based on. Please don't report problems with this build to the osu! team.

## The mods

There are four, all in the Difficulty Reduction column of the mod menu. Only one can be on at a time.

They work in all four modes: osu!, osu!taiko, osu!catch and osu!mania. In each mode they follow that mode's own scoring, so bonuses like swells and bananas never rewind, and in catch tiny droplets only rewind with Rewind on Not SS. In osu! a click that isn't on a circle or a slider counts as a miss: of the circle it was in time for, or as an extra click (clicking twice on a circle, the other button on a slider and spinners are fine; turn it off with "Rewind on clicks outside circles"). In taiko a drumroll counts as missed if you hit less than half its ticks, which you can change or turn off in the mod's settings, and hitting the drum when there's nothing to hit counts as a miss too (both keys on one note, drumrolls and swells are fine; turn it off with "Rewind on stray presses"). In mania, pressing a key when there's no note to hit in that column also rewinds (not before the first note, after the last, or in breaks); turn it off with "Rewind on stray presses". Holding a key more than 0.3 s after a normal note (change it with "Normal note hold limit"), or letting go of a long note more than 0.1 s late, rewinds too, and so does pressing a chord's notes more than 60 ms apart (long notes ending together have to be let go of within 90 ms; change it with "Chord limit"), and so does pressing notes that aren't a chord at the same moment (within 20 ms of each other, "Rewind on notes pressed together"); turn it off with "Rewind on held keys".

- **Rewind on Miss (RW):** a miss goes back a few notes, so you can try again.
- **Rewind on Not SS (RS):** a 100, a 50, a miss or anything else that would cost an SS goes back a few notes.
- **Rewind Overload on Miss (RO)** and **Rewind Overload on Not SS (OS):** the same two, but they also keep the map as hard as you can handle:
  - **A single slip plays on (osu!mania).** A stray press, a key held too long, a split chord or notes pressed together only lowers your speed, as every note was still hit. Slip again within the same few notes, or at the same note the next time you play it, and it rewinds. "Rewind on every slip" in the settings brings back the strict way, which the other rewind mods always use.
  - **Stuck spots slow down.** Five rewinds at the same spot and it repeats slower, at a speed worked out from how far you get in it, where you'd play it clean about three times out of five. Every clean pass goes a little faster, or most of the way back if the spot has only a few notes, every miss after the first in a row a little slower, and after enough clean passes in a row at full speed the map goes on. **How many is worked out for each spot**, from one to ten: more at a short spot that goes well by now, fewer where each one is a fight, always as many as are worth the time they take. It tries different numbers and learns from how your spots go in the next play on a later day. Full speed is the speed the map plays at for you, whether that's 80% or 140%. If a spot takes more than 15 tries, the goal comes down to what you can do there by now, so you don't spend minutes on one place.
  - **The first note after a rewind costs nothing.** Anyone can miss that one when they're dropped into the middle of a map, so it rewinds again but nothing slows down for it. Only if it keeps happening over and over at the same note does it count.
  - **Half of those spots come back later.** The game leaves them at the first clean pass after 8 tries. Once the map is over and your score is saved, it goes back to each of them for a few more tries, and then the results show. Esc goes straight to the results. What you still couldn't play then gets repeated at the first miss the next time you play the map. Which spots come back and which are practised in one go is picked at random, and the practice record keeps both apart, so it can show which way you remember better.
  - **Rewinds go back as far as teaches you the most.** There's no fixed distance. At each place you miss, a rewind goes back 2, 4 or 8 notes, and the practice record keeps which one it was, how often you got through it, and whether you hit the place at the first try the next time you played the map on a later day. The more it knows, the more often it picks the one that teaches you the most for the time it takes. A short one gives you more tries in the same time, so a long one only wins if you really remember more from it.
  - **You always see where to start.** A ring marks the first circle, and the music starts a few beats before it. Notes from before that are gone, and clicking too early does nothing. The pause gets longer if you keep missing the first note.
  - **The map follows your speed, faster or slower than normal.** It works out how likely you are to miss each note at any speed, from every note you tried in this map so far, and plays at the speed where you'd miss about once in 10 notes (more on maps with very fast notes, so you don't wait longer than you play). That's hard on purpose: you don't learn much from notes you hit anyway. "Notes between misses" in the settings makes it easier or harder. With each note you hit or miss it knows you a little better, and what it learnt carries over to the next play. Your plays of the map with the normal rewind count too, and so do those with mods that keep the rhythm, like Random. A map you haven't played yet starts a bit below what your other maps suggest, by how much more or less this one asks of you. It works the same above and below 100%, and can go as low as 1%. It won't go over your top speed, the fastest you've kept up for about 10 notes in a row, and that rises little by little while you go on at it without a miss. The pitch of the song stays the same, and the speed changes smoothly.
  - **Loose timing doesn't count as keeping up.** While your hits are further off the beat than they usually are for you on that map, the map doesn't get any faster, even if you miss nothing. It never slows down for it. Catch has no timing, so nothing changes there.
  - **Parts of a map share what you learnt.** If you cut a section out of a map to practise it, the cut starts at your speed from the whole map and knows its hard places, and what you learn in the cut counts in the whole map. They're matched by their notes, so it works for any two maps in your library that have a part in common.
  - **It knows the easy parts from the hard ones.** It works out from the map itself how hard each part is: how far and how fast you have to move in osu! and catch, and how many notes come at once in taiko and mania. An easy part plays faster, and the map slows down just before a hard part starts. Hitting everything in an easy part isn't taken as proof that you can play the rest that fast.
  - **It remembers your hard places.** From your last 8 plays of a map it works out where you miss more than in the rest of it, beyond what the map itself shows. The map slows down a bit just before those places, and if you miss there twice it starts repeating the spot right away instead of after five rewinds. Once you hit them, they go back to normal by themselves.
  - **You get your own map of everything you're bad at.** See the Practice map below.

  Everything about this can be changed in the mod's settings: how many rewinds, how many clean passes, how hard the speed pushes you, or always playing at normal speed. Whether it teaches you faster than the normal rewind isn't known yet.

A rewind plays backwards, pauses briefly so you can place your cursor, then resumes with a flash. The two normal mods go back about four notes, a bit further if the pattern starts there and less where the notes are far apart, and you can change how many in their settings. Rewind Overload works that out by itself (see above). In osu! a white circle shows where the first one is, the lines between circles only lead to circles that are there, and the music starts early enough for its whole approach circle. Clicking before it can be hit does nothing. If you keep missing that first note, the pause gets longer. A rewind never lands inside a slider, spinner or drumroll, or inside a hold note you still have to hold. In osu!mania a long note you already held stays done, and a repeated section ends soon after what went wrong instead of waiting for a long note to end. Circles you already hit or missed before where it lands don't show up again. You can't fail with these mods on.

**The Practice map** is in everyone's song list (search for "Practice"), with one difficulty for each mode, and one for each key count in mania. It starts out empty and fills by itself from what you play with Rewind or Rewind Overload:

- **The parts you get stuck at come here**, from all your maps, with their own part of the song and their own settings, like approach rate and circle size.
- **Only the hardest of them**: those you pass at the first try less often than the others. A part you pass right away teaches you little, so it makes room for another one, and comes back if you start missing it again.
- **So do the patterns you miss most.** The game looks at what you miss more often than other notes: big jumps, streams, chords, long notes, repeating sliders and so on. If one stands out, it finds parts with a lot of it in your other maps, about as hard as the ones you play.
- **Each part gets you ready for the next.** Before a hard part comes the one that helps with it most: one with the same moves at the same real speed, from another song. That one can have its own helper first, so the parts climb. No easy parts are added for it.
- **With Random on, a part keeps the notes where they were when you missed them**: the same jumps in osu!, the same columns in mania and the same colours in taiko, until you've learnt it. Random also leaves those parts as they are if you turn it on here, and only shuffles the rest.
- **What you've learnt goes away by itself**, whether you got good at it here or in the map it's from. Only your first try of a day counts for that (a new day starts at 4 a.m.): passing it again the same day shows what's still fresh, not what stuck, so a part goes away once you've passed it on enough different days. Parts you passed at the first try today make room for others until the next day. What you do in one counts in the other: your speed, your hard places and what's left to learn.
- **Each part plays at your speed on the map it's from.** With Rewind Overload, a part of a map you can play at 120% starts at about that, also right after one you can only play at 60%, and missing in one doesn't slow down the others.
- It takes about as much time as the maps you usually finish. Parts get repeated a lot, so that can be just a minute or two of music. The rest waits until there's room.
- A rewind never goes back into the part before. The map changes a little after you stop playing, never while you play.
- **One more difficulty, "all modes", mixes the four modes.** It appears once you have something to learn in any mode, and takes the hardest parts of every mode you play, one of each in turn, for as long as the other difficulties. Each part plays in its own mode with that mode's keys, and only that mode shows on screen. When the next part is in another mode, the song stops for a measure with that mode's name shown. Practice maps never end: after the parts, the one you play goes on for up to 15 minutes with new parts of your own maps, never the same twice: the ones you'd most likely miss on the first try at the speed the map will play them, and between them the parts you're stuck at again, each time with the notes somewhere else. The new parts that help most with what you're stuck at come first. No pattern names are used: the game keeps a catalog of every shape three notes in a row can have (how long after the note before, how far, which turn, circle or slider; in mania keys, repeated keys, holds; 110 million combinations in osu!), learns from your first tries which shapes you miss more than the speed explains, and only trusts that once it holds up on maps it didn't learn from. It writes the catalog to shapes-<mode>.txt in the game's folder. Each part's music starts two beats before its first note (or as early as that note needs to come into sight), not a whole measure: a sixth of the Practice map was waiting between parts. If you then miss more in the first second of parts than you did with a measure, by more than chance, parts start a measure before again by themselves. In the Practice map hard notes don't slow down: each part plays at the speed you play the rest of its map, so a part you can't do yet is missed until it repeats, slower if needed, and is learnt at that speed. If your record has changed since the Practice map was made, it shows "Updating" and makes it again before it starts, so you never play old parts. When you get to the end, the game keeps your score and starts a next round at once, made from your record with that round in it. Rewind Overload doesn't slow down where the catalog finds you miss a shape as often at any speed: it repeats it at full speed. Each mode's own Practice map goes on in its mode; in the map of every mode, each round has parts of every mode you play: first the parts you haven't passed at the first try today, then parts of other maps with what you miss most, and the parts you passed today last. Press Esc to leave. Rewind and Rewind Overload work there too, with each mode's default settings, and never go back into another mode's part. No replays are kept for it.
- **"all modes" also plays any other map.** Pick "all modes" as the game mode and every map shows, and is played through whole in each mode in turn: osu!, then taiko, catch and mania, whatever mode the map was made for. Between modes the song stops for a measure with the next mode's name shown, then starts again just before the first note. A mania map's long notes are plain notes in the other modes. Every mod of the four modes is there too, played by each mode that has it, with its default settings (no Autoplay or Cinema), and one of its own: **Random Modes** (RM) plays the four modes in a random order, so any of them can come first or next. **No osu!** (XO), **No taiko** (XT), **No catch** (XC) and **No mania** (XM) leave that mode out, at most two of them at once; on the Practice map the left-out parts become breaks.

The number of rewinds is saved with each score and shows on the results screen and in the song list's scores (REWINDS).

With Rewind Overload, so is your top speed in that play (TOP SPEED): the fastest you kept up for 30 notes in a row without a miss, for the map as a whole: an easy part played at 130% doesn't count as 130%. The score is multiplied by it, so a play at 65% is worth 65% of the points and one at 120% is worth 120%, and a slow play can't beat a faster one just for being easier. Scores you already had get their speed from the practice record the first time you start this version, where it's clear which play they are from.

The rewind distance, animation length and pause can be changed in each mod's settings.

**Overlap Colours (OC)** for osu!, in the Fun column, gives circles that overlap different colours, along with their shrinking rings, so you can see which ring belongs to which circle. The colours are always the same ones, whatever your skin or the map's skin says: blue when nothing overlaps, then yellow, pink, green, purple and white.

There's also **Column Colours (CC)** for osu!mania, in the Fun column of the mod menu. Every key gets its own colour, the same at any key count and with any skin or map skin: A red, S orange, D yellow, F green, Space white, J cyan, K blue, L purple, ; pink (by the game's default keys). With classic-style skins, notes are drawn as plain bars of that colour.

Other things this build adds:

- **Your mods are remembered, for each mode on its own.** osu!, taiko, catch and mania each keep the mods you picked there, with their settings: switch to mania and your mania mods come back, switch to osu! and your osu! mods do. They are still selected the next time you open the game.
- **Your map is remembered, for each mode on its own.** Each mode keeps the map you last selected there: switch to mania and your mania map comes back, switch to osu! and your osu! map does. After a restart the song list opens on it instead of a random map.
- **Your tablet area or mouse sensitivity adjusts itself.** After each osu! play the game looks at where you clicked. If your clicks keep landing off the circles in a way the settings can fix (to one side, too short, too far or turned), it changes the tablet's area, or the mouse's sensitivity with "High precision mouse" on, and tells you what it changed. It never does so during a map, and only when it's sure you would have hit more circles. If you set the old values again, they stay.
- **No waiting.** Long intros and breaks are skipped by themselves, stopping a second before the next note like the Skip button does, and the results come up right after the last note even if the map's storyboard goes on. Turn it off with "Skip intros, breaks and outros by itself" in Settings, Gameplay.
- **OBS recordings are smooth by themselves.** While OBS captures the game (Windows, "Game Capture"), it's drawn at a rate that fits both the video and your screen, for example 300 frames a second for a 60 fps video on a 50 Hz screen. If your graphics card can't keep up, it goes lower. When OBS stops, your own frame limiter is back.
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

Your data is kept in `%APPDATA%\rewind-trainer`. The first-time copy only reads your osu! folder and never changes it, and your login isn't copied. How each play with a rewind mod went (misses, speeds and timing) is kept in `practice-log.jsonl` in that folder, which is how Rewind Overload knows how fast you played a map last time. You can delete it.

**Sharing your practice record (only if you say yes).** The first time you start it, the game asks once whether you want to help make Rewind Trainer better by sharing that record anonymously. If you say yes, `practice-log.jsonl` and `practice-notes.jsonl` are sent to the Rewind Trainer data server, never while you're playing. They hold which notes you hit and missed, at what speed, with which mods and on which maps. No name, account, replays or other files are sent; your copy is identified only by a random number. You can turn it off any time in Settings > Gameplay ("Share practice data anonymously"), and everything you shared is then deleted from the server.

Beatmaps and skins are linked rather than duplicated, so they take almost no extra disk space. After that the two are separate: changes in one don't appear in the other.

## What this build leaves out

- **No online features.** It has no login, leaderboards, multiplayer, beatmap downloads, error reporting or osu! updates, and it doesn't connect to the osu! servers. It only asks GitHub whether a new Rewind Trainer is out, and sends your practice record to the Rewind Trainer data server if you agreed to share it. Scores are only saved on your computer. Parts of the interface still show these features, but they don't work.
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

Two rules of Rewind Overload were checked against public research data. Nothing from these datasets is included in the download.

| Dataset | Used for | Licence |
| --- | --- | --- |
| Rachaveti & Varadhan (2020), "Data on the motor learning of a sequential task over 15 days", *Data in Brief* 29:105234 | How much of a day's practice is still there the next morning | CC BY 4.0 |
| Dhakal, Feit, Kristensson & Oulasvirta (2018), "Observations on Typing from 136 Million Keystrokes", CHI '18, doi:10.1145/3173574.3174220 | Pressing the same key again soon after is slow and improves little with practice; the mania limits for held keys and notes pressed together | Non-commercial research use, with this credit |

These changes were made to the original client: the rewind mods, online features turned off, a new name and logo, a changed intro and a font swap. The commit history has the details.

The software and resources come with no warranty, as described in their licences. Other libraries it uses are under their own licences, listed by their packages.
