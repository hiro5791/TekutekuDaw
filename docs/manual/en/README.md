# Tekuteku DAW manual

Tekuteku DAW is a music-making app for Windows. You can place notes on screen to build a song, and you can also ask Claude things like "add a bass line here": Claude then edits the same song through commands. Notes you place are shown in blue and notes Claude places in orange, so you can always tell who wrote which part.

- [Starting and saving](#starting-and-saving)
- [The window](#the-window)
- [Making a song](#making-a-song)
- [Arrange view](#arrange-view)
- [Piano roll](#piano-roll)
- [Drums](#drums)
- [Chord track and accompaniment](#chord-track-and-accompaniment)
- [Tempo, time signature and key](#tempo-time-signature-and-key)
- [Loop playback](#loop-playback)
- [Markers](#markers)
- [Export](#export)
- [Making music with Claude](#making-music-with-claude)
- [Keyboard](#keyboard)
- [Language](#language)
- [Commands](#commands)
- [Troubleshooting](#troubleshooting)

## Starting and saving

Opening `TekutekuDaw.exe` shows the start screen. Choose "New project" to start a song, "Open" to pick a song on your PC, or double-click one of the recent projects on the right.

Each song lives in its own folder (a project). New projects go in "Documents\Tekuteku DAW\song name" unless you choose another location when you create one.

```
Documents\Tekuteku DAW\song name\
  song name.tkdaw             the song
  song name.tkdaw.history     change history
  Audio\                      recordings and imported audio files
  Exports\                    WAV and MIDI exports (the default export location)
```

Copy the folder to take the whole song, recordings included, somewhere else. Once a song is open, the File menu offers:

- **New project** (Ctrl+N), **Open** (Ctrl+O), **Recent projects**: close the current song and open another.
- **Save as** (Ctrl+Shift+S): copy the whole project folder under a new name and open the copy. Handy for trying a different arrangement.
- **Open the project folder**: show the folder in File Explorer.

You can also double-click a song file (`.tkdaw`) in File Explorer to open it (installer and Microsoft Store versions; the portable version writes nothing to your PC, so open songs from the app's Open command). If the app is already running, the song opens in that window.

Songs made with version 0.1.0 or earlier (`song name.tkd.json`) still open from Open and Recent projects, and keep their name when saved. Double-clicking works only for `.tkdaw` files, because Windows treats `.tkd.json` as a .json file. Songs from even earlier versions (a `.tkd.json` file outside a project folder, with a "song name.files" folder next to it) open too.

There is no Save button. The song is saved automatically every time you change something. The change history is kept next to it in a `.tkdaw.history` file, so Undo still works after you close and reopen the app (up to 200 steps).

Song files (`.tkdaw`) are plain text (JSON), so you can open one in Notepad to see what is inside.

## The window

A song opens in the view (Arrange, Piano roll, Score or Mixer) and with the track you had when you last closed it. A song you open for the first time starts in the piano roll.

![Arrange view](images/arrange.png)

- **Menu bar**: File (projects and export), Edit, Track, Record, View, Settings (display language), Help.
- **First row**: play, stop and record, the current position (bar:beat), tempo, time signature, key, metronome, keys, undo and redo. Switch between Arrange, Piano roll, Score and Mixer on the right.
- **Second row**: only the tools for the current view. In Arrange: the track shown, add a track, sound, zoom. The piano roll adds the length of new notes, grid, quantize, show key notes and chords to part. Score and Mixer have no second row.
- **Timeline header** (top of the view): bar numbers, time-signature and tempo changes, markers (yellow tags) and the chord track (purple strip).
- **Right panel**: the change history, newest first. Blue entries are yours and orange ones are Claude's. Hide it with View > History panel.
- **Bottom row**: messages, and whether the app is accepting commands from Claude.

Positions are written as "bar:beat". "5:1" is bar 5, beat 1, and "5:2.5" is the offbeat after beat 2 of bar 5 (one eighth note later).

## Making a song

Here is one way to make a short eight-bar song.

1. **Set the tempo and key**: type 100 in Tempo and C in Key on the top row, then press Enter.
2. **Write the chords**: double-click the purple chord strip in the Arrange view, type "C" and click OK. Add G, Am and F the same way, one bar each.
3. **Make an accompaniment**: add a track called "Keys", set its Sound to Piano, then choose "Quarter-note strums" from "Chords → part". Chords that follow the chord track appear.
4. **Make a bass line**: add a "Bass" track with the Bass sound and choose "Bass (eighths)" from "Chords → part".
5. **Add drums**: add a track and set its Sound to Drums. The piano-roll rows change to kick, snare, hi-hat and the other drum names. Click cells to place hits.
6. **Write a melody**: select the melody track and place notes in the piano roll. With "Show key notes" on, rows for notes in the key are highlighted.
7. **Repeat it**: in the Arrange view, hold Ctrl and drag a four-bar clip to copy it later in the song.
8. **Listen and export**: press Space to play, then click "Export WAV".

## Arrange view

This view shows the whole song as "clips" (blocks of notes) on each track.

| To do this | Do this |
|---|---|
| Create a clip | Double-click empty space (makes a one-bar clip) |
| Move it | Drag the clip (by bar; hold Shift to move by beat) |
| Change its length | Drag the clip's right edge |
| Copy it | Hold Ctrl and drag |
| Edit its notes | Double-click the clip (opens the piano roll) |
| Delete it | Select it and press Delete, or right-click → Delete |
| Select several clips | Drag from an empty spot to draw a box, Ctrl+click (again to deselect), or Ctrl+A for all |
| Move or copy selected clips together | Drag any selected clip (hold Ctrl to copy). Delete removes them all |
| Copy and paste | Ctrl+C copies, Ctrl+V pastes at the cursor starting from the selected track (Ctrl+X cuts). Clips across several tracks keep their track layout |
| Split, repeat or rename | Right-click menu |
| Mute or solo | M and S in the left panel |
| Rename, reorder, delete or duplicate a track | Right-click the track name in the left panel |
| Duplicate a track | Track → "Duplicate track" (Ctrl+D). Copies the sound, effects, mixer settings and automation, and places "Name 2" just below |

**Looping**: right-click → "Repeat twice" makes the clip repeat its contents. The repeats are drawn in a lighter color, and dragging the clip's right edge adds more of them. Editing a note in the original changes every repeat.

## Piano roll

![Piano roll](images/roll.png)

The piano roll edits the notes of the selected track on a grid: time runs left to right and pitch runs bottom to top. Notes on other tracks are shown in grey, so you can see how the parts line up while you write.

| To do this | Do this |
|---|---|
| Add a note | Click an empty cell (you hear the note). Keep the button down and drag right to set the length as you place it |
| Move it | Drag the note |
| Change its length | Drag the note's right edge |
| Delete it | Right-click the note |
| Add articulation, slur or pedal | Double-click the note (choose from the menu) |
| Select notes | Right-drag from an empty spot to draw a box, Ctrl+click a note (again to deselect), Ctrl+drag from an empty spot to draw a box, or Ctrl+A for all |
| Move selected notes together | Drag any selected note. Up/Down moves them a semitone (Shift+Up/Down an octave), Left/Right one grid step |
| Delete selected notes | Delete |
| Copy and paste | Ctrl+C copies, Ctrl+V pastes at the cursor (Ctrl+X cuts) |
| Change velocity | Drag the bars in the Velocity strip at the bottom |
| Line notes up | Click Quantize (snaps to the grid) |

- **Note length**: the length of new notes. When you click a note, resize one, or drag out a new one, the next note you place gets that length and this box shows it (a length not in the list shows as, for example, "2.25 beats"). The list runs from whole notes to thirty-second notes, including dotted notes (dotted half, quarter and eighth) and triplets (half, quarter, eighth and sixteenth). If the grid does not fit the length you choose, the grid changes to one that does (a triplet grid for triplets).
- **Grid**: the step used when placing and moving notes: 1/4 to 1/32, plus triplets (1/8 and 1/16 triplets).
- **Show key notes**: highlights the rows for notes in the key (for C: C D E F G A B).
- **+ / −**: zoom in and out horizontally.

Selected notes have a black outline. Clicking an empty spot while notes are selected deselects them (no note is placed); Esc also deselects. Double-clicking a selected note applies articulation and the like to every selected note. Pasted notes stay selected.

Middle C is the row labeled "C4".

### Articulation, slurs and pedal

Double-click a note to open its menu. What you add there changes how the note sounds and is written in the score.

- **Staccato**: play the note short (it sounds for half its length). In the score the note gets a dot; in the piano roll a "•" appears at its right end.
- **Accent**: play this note harder. The score shows ">".
- **Tenuto**: hold the note for its full length. The score shows a short line.
- **No articulation**: removes the articulation.
- **Slur to the next note**: joins this note smoothly to the next one without a break. Set it on several notes in a row to make one long slur. An arc shows it in the score and in the piano roll.
- **Press the pedal at this note** / **Release the pedal at the end of this note**: the piano's right pedal. While it is down, notes keep ringing after you let go of the key. Choosing Press again on a later note while the pedal is down re-presses it there.
- **Pedal every bar**: re-presses the pedal at the start of every bar of the track. **Remove all pedal** takes it off. Both are also in the Track menu.

Pedal ranges show as a gray strip just under the timeline header in the piano roll. The score writes "Ped." where it goes down and "*" where it comes up, below the staff.

## Drums

![Drum input](images/drums.png)

When the selected track uses the Drums sound, the piano-roll rows become drum names: kick, snare, closed hi-hat, open hi-hat, toms, clap, rimshot, crash and ride. Click a cell to place a hit and click it again to remove it. With the grid set to 1/16 you can program sixteenth-note patterns.

## Sounds

The Sound list on the second row changes the selected track's sound.

- **Built-in sounds**: Lead, Piano, Electric piano, Organ, Strings, Pad, Brass, Pluck, Bell, Bass, Sub bass, Sine and Drums. No files needed.
- **Adjust…**: next to a built-in sound, Adjust… lets you change the waveform, attack, release, brightness (filter), vibrato and more with sliders. Preview plays it right away, and Reset to preset undoes your changes.
- **Audio file…**: pick a sound file of your own (WAV, MP3 and so on) and it plays at the pitch of each note (a sampler). The file is copied into a "song-name.files" folder next to the song, so you can move the song folder as a whole. Adjust… sets the file's original pitch, whether it plays to the end (for drums and effects) and whether it loops while held.
- **SoundFont…**: a SoundFont (.sf2) is a file of recorded real instruments such as piano or guitar. Pick a file to see its presets; selecting one plays it. Choosing a drum preset (bank 128) turns the piano roll into drum input. Keep SoundFonts in "Documents\Tekuteku DAW\SoundFonts" to call them by file name. The app doesn't include a SoundFont, so get one you want to use (check its license).

Tracks whose file can't be found are skipped, and the bottom row tells you so.

## Mixer

![Mixer](images/mixer.png)

Mixer on the second row shows every track's volume, pan and effects in one place. Tracks, buses and the master appear as vertical strips from left to right.

- **Fader**: the vertical slider is the volume, shown in dB below it. The meter beside it shows the level during playback; it turns yellow near 0 dB and red when it is about to go over.
- **Pan**: where the sound sits between left and right.
- **M / S**: mute and solo.
- **Effects**: add one with "+ Effect". Sound passes through them from top to bottom. Click an effect's name to open its settings; move the controls during playback to hear the change right away. Right-click to turn it on or off, reorder it or remove it.
  - EQ (bass, mid and treble), Compressor (evens out loud and soft parts), Reverb (room sound), Delay (echo), Chorus (thickens by wobbling the pitch slightly), Drive (distortion), Filter (cuts highs or lows), Limiter (stops the level at a ceiling so it doesn't clip; best on the master).
- **Buses and sends**: a new song starts with a "Reverb" bus and a "Delay" bus. Raise a track's "→ Reverb" slider to send that track to the reverb as well. Several tracks can share the same reverb this way. "+ Bus" adds more.
- **Master**: where everything ends up. A limiter here keeps exported audio from clipping.

Double-click a slider to reset it. Changes made in the mixer during playback are heard a moment later.

### Automation

Use automation to change a value during the song: raise the volume in the chorus, fade out at the end, open a filter gradually, and so on. Right-click a track name (on the left of the arrange view, or at the top of a mixer strip), choose Automation…, pick what to change and write one "bar:beat = value" per line.

```
1:1 = 0.8
9:1 = 0.8
13:1 = 0.2
```

Here the value stays at 0.8 until bar 9, then moves smoothly down to 0.2 by bar 13. "Add the current value at the cursor" inserts a line at the green cursor. You can automate volume, pan, send amounts and every effect setting. Automated values are drawn as purple lines on the track in the arrange view. An automated value follows its points instead of the slider.

## Score

Click "Score" (Ctrl+4) to see the song as sheet music.

- Each track gets its own staff. Low tracks (such as bass) use the bass clef; the others use the treble clef. Audio tracks are not shown.
- A track with a wide range and plenty of notes both above and below middle C (C4), such as two-handed piano, is written on a grand staff: treble clef above, bass clef below, split at middle C.
- When notes of different lengths overlap (a melody moving over a held note, for example), they are written in two voices: an upper voice with stems up and a lower voice with stems down.
- Drum tracks are written on a drum staff: kick in the bottom space, snare in the middle space, toms around it, and hi-hat, ride, crash and other cymbals near the top with x noteheads. Hand-played sounds have stems up; foot-played ones (kick, pedal hi-hat) are a separate voice with stems down. A drum hit is about when it is struck, so its length is written as "until the next hit, at most to the next beat".
- The key signature comes from the Key box and the time signature from the time signature box. Chords are written above the staff and markers in boxes.
- Notes are written as placed, with values down to thirty-second notes and triplets (sixteenth, eighth, quarter and half-note triplets). Triplets get a "3". Notes that fit no grid exactly, such as notes played in on a keyboard, are moved to the nearest sixteenth. Notes that cross a barline are written with ties.
- Dynamics (pp, p, mp, mf, f, ff) are worked out bar by bar from how hard the notes are played, and written where they change.
- Articulations (staccato, accent, tenuto), slurs and pedal marks ("Ped." and "*") are written too. See "Articulation, slurs and pedal" under Piano roll for how to add them.
- When the key changes partway through (see "Tempo, time signature and key"), the new key signature is written at that bar.
- A note outside the key is spelled to match the chord when it belongs to the chord (G# under an E chord); otherwise it is a sharp when the next note goes up and a flat when it goes down.
- Click the score to move the cursor there; Space plays from that point. While playing, a red line moves across the score.
- You cannot write notes on the score. Place them in the piano roll.

To share the score, the File menu has two items:

- **Export score (MusicXML)**: the common format for notation apps. Open it in MuseScore or another notation app to keep editing it as sheet music.
- **Print score** (Ctrl+P): lays the score out for the paper and prints it. Choose "Microsoft Print to PDF" as the printer to get a PDF file.

## Recording

### Recording vocals

1. Choose "+ Track" → "Audio track (for recording vocals)".
2. Click where you want to start so the green cursor is there.
3. Press "● Record" (or the R key). After a one-bar count-in the backing plays and the microphone is recorded. The status bar shows the input level; if it says "too loud", move a little away from the mic.
4. Press "● Record" or Space again to stop. The take appears on the track as a waveform.

Recording again over the same place replaces that part of the earlier take (use Undo if you prefer the old one). Takes are clips: move them, and right-click for "Split here", "Gain…" and "Fades…". The files go into the "songname.files" folder next to the song.

Listen to the backing on headphones so it doesn't leak into the mic.

### Recording what you play

Select an instrument track and press "● Record": the notes you play go onto that track. Without a MIDI keyboard, press "⌨ Keys" to play with the PC keyboard.

| Keys | Notes |
|---|---|
| A S D F G H J K | C D E F G A B C (white keys) |
| W E T Y U | C# D# F# G# A# (black keys) |
| Z / X | One octave down / up |

Played notes are never exactly on the beat; "Quantize" afterwards tidies them up.

### Metronome and recording settings

"Metronome" plays a click during playback and recording (it is never exported). It starts off. Right-click the "Metronome" button, or choose Playback → "Metronome settings…", to pick its sound (click, beep, wood block or cowbell) and set its volume from 0 to 100; "Try it" plays a sample. "Recording settings…" chooses the microphone, the MIDI keyboard, the count-in (none, 1 or 2 bars) and the latency correction. If your recorded vocals sound late against the backing, raise the correction by about 20 to 50.

To place an audio file (WAV, MP3 and so on) at the cursor, choose "+ Track" → "Import an audio file…".

## Chord track and accompaniment

The purple strip in the timeline header is the chord track. Writing the song's chords here lets you see the current chord while you write a melody.

- **Add or change a chord**: double-click the purple strip and type a chord name (C, Am, G7, Fmaj7, Dm7, F/A and so on). Leave it empty and click OK to remove the chord.
- **Remove a chord**: right-click it → Delete.
- **Turn chords into a part**: select a track, click "Chords → part" and choose a style. Notes on that track within the chord range are replaced.

| Style | What it plays |
|---|---|
| Held chords | The chord, held for its full length |
| Quarter-note strums | The chord on every quarter note |
| Arpeggio | The chord notes one at a time, in eighth notes |
| Bass (roots) | The chord's root, held |
| Bass (eighths) | The chord's root on every eighth note |

## Tempo, time signature and key

Type into Tempo, Time sig or Key on the top row and press Enter.

To change key partway through a song, put the cursor on the bar where it changes and choose Edit > Change key from the cursor's bar…, then type the new key. The key changes from that bar on, for the key notes shown in the piano roll and for the key signature in the score. The timeline header shows the change as "Key: G". To remove it, do the same at that bar, leave the box empty and press OK.

### Inserting and deleting bars

To add bars partway through a song (an intro, or one more bar in the middle), put the cursor on that bar, choose Edit > Insert bars at the cursor's bar… and type how many. Everything from that bar on (notes on every track, chords, markers, tempo, time signature and key changes, pedal and automation) moves back together.

Edit > Delete bars from the cursor's bar… does the opposite: it deletes that many bars from there and moves what follows forward. If a tempo, time signature or key change was inside the deleted bars, it is put back where the gap closed, so the rest of the song keeps its tempo, time signature and key.

To change the tempo or time signature partway through a song, put the cursor in that bar and choose Edit → "Change tempo from the cursor's bar…" or "Change time signature from the cursor's bar…". Leave the box empty and click OK to remove the change at that bar. Changes are shown in the timeline header as "♩=120" or "3/4". You can also ask Claude or use a command (`daw tempo 120 --at 9:1`, `daw time-sig 3/4 --bar 17`).

## Loop playback

To listen to the same part again and again while you fix it, use loop playback.

- Drag sideways along the top band (where the bar numbers are) in the Arrange view or the piano roll. The bars you drag over become the loop range, an orange line appears in the band, and looping turns on.
- The Loop button on the top row, or the L key, turns looping on and off. Turning it on without a range uses four bars from the cursor's bar.
- With looping on, playback goes back to the start of the range when it reaches the end, until you stop it. If the cursor is outside the range, playback starts at the start of the range.
- It is also in the Playback menu.
- The loop range and whether looping is on are saved with the song, so they are the same the next time you open it. Undo does not change them. Inserting or deleting bars moves the range with the music.

## Markers

Double-click the top band of the timeline header to put a marker (a label such as "Verse" or "Chorus") on that bar. Right-click a marker to rename it, move it to the cursor or delete it. A single click on the header moves the cursor (the green line) there, and Space starts playback from it.

## Import and export

All of these are on the File menu.

- **Import audio file**: places a WAV, MP3 or similar file at the cursor (see Recording).
- **Import MIDI file**: reads a MIDI file from another music app, or one you downloaded, starting at the bar with the cursor. Each MIDI track (and channel) becomes a track, with the closest built-in sound (drums stay drums). If the song is still empty, the file's tempo, time signatures and markers come in too.

Exports go to the project's Exports folder unless you choose another place.

- **Export WAV** (Ctrl+E): an audio file you can use in other apps or in videos.
- **Export MP3**: a smaller audio file, handy for email or a blog (it uses the MP3 encoder built into Windows).
- **Export each track as WAV**: one WAV per track, in a "song name stems" folder inside Exports. Every file starts at the top of the song and has the same length, so lining them up in another app gives you the original song. Muted tracks are skipped.
- **Export loop range as WAV / MP3**: exports only the loop range (the orange line in the top band), for example to share just the chorus. Notes and reverb that started before the range are included, and the file ends exactly at the end of the range. Not available when there is no loop range.
- **Export score (MusicXML)**: a score file for notation apps, with notes, rests, ties, triplets, dynamics, articulations, slurs, pedal, key signatures (including key changes), time signatures, chords, markers, tempo, grand staves, two voices and drum parts (see the Score section).
- **Print score** (Ctrl+P): prints the score. Choose "Microsoft Print to PDF" to get a PDF.
- **Export MIDI**: note data that other music apps (such as Waveform Free) can open. It includes the tempo, time signatures, markers and each track's notes. Drums are written with the standard MIDI drum numbers.

## Making music with Claude

While the app is open it accepts commands from Claude (the bottom row says it is accepting commands). Open Claude Code in the Tekuteku DAW folder and ask things like:

- "Add four bars of piano accompaniment over C G Am F."
- "Put drums in the chorus, a straight eight-beat."
- "Make bar 2 of this melody a little higher."
- "Repeat the four bars of the verse again from bar 9."
- "Tell me how the song is structured right now."

Claude edits the song through commands and the changes show up on screen right away. Notes Claude places are orange and yours are blue, and the history records who made each change. If you don't like a change, Undo (Ctrl+Z) takes it back. You can also fix something yourself on screen and then ask Claude to carry on: Claude always reads the latest version of the song before editing it.

Claude can also check its work by looking at a screenshot of the window (`daw screenshot`) or at images of the piano roll and arrange view (`daw export png`, `daw export arrange`).

### MCP server

`daw.exe mcp` runs Tekuteku DAW as an MCP server. MCP is a standard way for AI assistants such as Claude to use apps as tools. Register it with Claude Code or the Claude desktop app and Claude can edit the song (the `daw` tool) and look at the window (the `screenshot` tool) from any conversation. To register it with Claude Code, run this in PowerShell. This is where the installer puts `daw.exe`; for the portable version, use the `daw.exe` in the folder you extracted.

```powershell
claude mcp add -s user tekuteku-daw -- "$env:LOCALAPPDATA\TekutekuDaw\current\daw.exe" mcp
```

## Keyboard

| Key | Action |
|---|---|
| Space | Play or stop (from the cursor; stopping goes back to the cursor) |
| Shift + Space | Stop where you are (the cursor stays there, so the next play carries on from that point) |
| Home | Go back to the start (while playing, play again from the start) |
| Ctrl+Z | Undo |
| Ctrl+Y | Redo |
| Ctrl+N / Ctrl+O | New project / Open |
| Ctrl+Shift+S | Save as |
| Ctrl+E | Export WAV |
| Ctrl+T | Add an instrument track |
| Ctrl+D | Duplicate the selected track |
| Ctrl+1 / 2 / 3 / 4 | Arrange / Piano roll / Mixer / Score |
| Ctrl+P | Print score |
| Ctrl++ / Ctrl+- | Zoom in / out |
| F1 | Open this manual |
| Delete | Delete the selected clip in the Arrange view (the selected notes in the piano roll) |
| Ctrl+A / Ctrl+C / Ctrl+X / Ctrl+V | Notes in the piano roll, clips in the Arrange view: select all / copy / cut / paste at the cursor |
| Up/Down / Shift+Up/Down / Left/Right | In the piano roll: move selected notes a semitone / an octave / one grid step |
| Esc | In the piano roll or Arrange view: deselect |
| R | Start or stop recording |
| L | Turn loop playback on or off |
| A–K, W–U, Z, X | Play notes while "⌨ Keys" is on |

## Language

Choose one of 23 languages from Settings > Language. Your choice is remembered next time. In Arabic and Persian the window is laid out right to left (the timeline still runs left to right).

## Commands

You can use the same commands Claude uses (`daw.exe`) from PowerShell. In the folder that contains `daw.exe`, this lists them all:

```powershell
.\daw.exe help
```

Common ones (`.\daw.exe` is shortened to `daw` here):

| Command | What it does |
|---|---|
| `daw new "song name"` | Create a project folder (`--dir` for the location) |
| `daw open "project folder"` / `daw projects` | Open in the app / list recent projects |
| `daw save-as "new name"` | Save the whole project under a new name |
| `daw state` | Show the song: tracks, clips, notes, chords and markers |
| `daw add-notes --track Melody --melody "C4/1 D4/1 E4/2" --at 5:1` | Place notes in order (pitch/length, `-` is a rest) |
| `daw chords "C G Am F" --at 1:1` | Put chords on the chord track |
| `daw chords-to-track --track Keys --style arp` | Make a part from the chords |
| `daw drums --track Drums --kick "x...x..." --snare "....x..."` | Place a drum pattern |
| `daw duplicate-clip --clip c3 --at 9:1` | Copy a clip |
| `daw copy-range --from 1:1 --to 5:1 --dest 9:1` | Copy a range on all tracks |
| `daw add-marker --name Chorus --at 9:1` | Add a marker |
| `daw sounds` | List the built-in sounds and the settings you can adjust |
| `daw sound --track Melody --attack 0.2 --cutoff 1500` | Adjust a built-in sound (`--reset` undoes it) |
| `daw sample --track Voice --file voice.wav --root C4` | Play a track with an audio file |
| `daw soundfont --track Piano --file GM.sf2 --preset 0` | Use a SoundFont preset (`--name Piano` picks by name) |
| `daw mixer` | Show volume, pan, effects and sends |
| `daw add-effect --track Vocal --type reverb --mix 0.2` | Add an effect (`--master` for the master) |
| `daw send --track Piano --bus Reverb --level 0.3` | Send to the reverb bus |
| `daw automation --track Melody --param volume --points "1:1=0.8, 9:1=0.2"` | Change a value during the song |
| `daw record --track Vocal --from 5:1 --bars 4` | Record (while the app is open) |
| `daw import-audio --file voice.wav --at 5:1` | Place an audio file |
| `daw export wav song.wav` | Export a WAV file |
| `daw export mp3 song.mp3` / `daw export stems folder` | Export MP3 / export each track |
| `daw insert-bars --bar 5 --count 2` / `daw remove-bars --bar 5 --count 2` | Insert 2 bars at bar 5 / delete 2 bars from bar 5 |
| `daw key G --bar 17` | Change key to G from bar 17 (`daw remove-key --bar 17` removes it) |
| `daw note-style --track Melody --ids n5,n6 --art staccato` | Add an articulation (`--slur on` for a slur) |
| `daw pedal --track Piano --bars` | Pedal every bar (`--down 5:1`, `--up 6:1`, `--clear`) |
| `daw export musicxml song.musicxml` / `daw export score score.png` | Export the score as MusicXML / as an image |
| `daw import-midi song.mid --at 1:1` | Import a MIDI file |

When the app has the same song open, commands go through the app and the changes appear on screen right away. Otherwise the command edits the song file directly.

## Troubleshooting

- **No sound**: check the Windows volume and output device. Also check that the track's M (mute) is off and that S (solo) isn't on for another track.
- **Claude's changes don't appear on screen**: if the bottom row says the app is not accepting commands, another program is using port 8765. Make sure Tekuteku DAW isn't open twice.
- **An audio-file or SoundFont track is silent**: check that the file hasn't been moved or deleted. A SoundFont isn't stored in the song file; the song only remembers where it is.
- **Deleted something by mistake**: Ctrl+Z brings it back, even after the app has been closed and reopened.
