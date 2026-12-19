# Changelog

All notable changes to Tekuteku DAW are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project uses [Semantic Versioning](https://semver.org/).
The release workflow uses the section for the tagged version as the release notes and fails if the section is missing.

## [Unreleased]

### Added
- Piano roll: right-drag from an empty spot to select the notes inside a box (Ctrl keeps the earlier selection).
- Arrange view: select several clips by dragging a box from an empty spot, Ctrl+click or Ctrl+A; drag them together (Ctrl to copy), delete them, and copy, cut and paste them with Ctrl+C, Ctrl+X and Ctrl+V.
- Duplicate track (Track menu, track name right-click, Ctrl+D): copies the sound, effects, mixer settings and automation. Also `daw duplicate-track`.
- Edit menu: change the tempo or time signature from the cursor's bar.
- File menu: export only the loop range as WAV or MP3. Also `daw export wav|mp3 <file> --from --to`.
- Metronome settings are now their own dialog (right-click the Metronome button, or Playback → Metronome settings…), separate from Recording settings.
- Metronome sound and volume: click, beep, wood block or cowbell, volume 0 to 100, with a "Try it" button. Also `daw rec-settings --metro-sound --metro-volume`.

- Score view (Ctrl+4): shows the song as sheet music, one staff per instrument track, with key and time signatures, chords, markers, ties and beams. Click it to move the cursor; the playhead moves across it while playing. Notes are written as placed, down to thirty-second notes and sixteenth, eighth, quarter and half-note triplets (marked with a "3"); notes that fit no grid exactly go to the nearest sixteenth. Wide-range tracks such as two-handed piano get a grand staff, overlapping notes of different lengths are split into two voices, and dynamics come from note velocities. Out-of-key notes follow the chord or the melody's direction for sharps and flats. Drum tracks are written on a drum staff with x noteheads, feet in a stems-down voice; audio tracks are left out.
- Articulations, slurs and pedal: double-click a note in the piano roll to give it staccato (played short), accent (played harder) or tenuto, to slur it to the next note, or to press or release the piano's sustain pedal there. "Pedal every bar" re-presses the pedal at each bar; it and "Remove all pedal" are also in the Track menu. They change the sound, show in the piano roll, and are written in the score, MusicXML (articulations, slurs, Ped. and *) and MIDI (the pedal as controller 64). Command line: `daw note-style`, `daw pedal`, and `--art`/`--slur` on `daw update-note`.
- Select notes in the piano roll: Ctrl+click notes, Ctrl+drag a box, or Ctrl+A. Drag any selected note to move them all; Up/Down changes their pitch by a semitone (Shift for an octave), Left/Right moves them one grid step, Delete removes them. Ctrl+C, Ctrl+X and Ctrl+V copy, cut and paste at the cursor; these are also in the Edit menu.
- Loop playback: drag along the top band of the Arrange view or piano roll to set a loop range, and playback repeats it until you stop. The Loop button, the L key and the new Playback menu turn it on and off. The range is saved with the song.
- Edit > Insert bars at the cursor's bar… and Delete bars from the cursor's bar…: insert empty bars, or delete bars and close the gap. Notes on every track, chords, markers, tempo, time signature and key changes, pedal and automation all move together. Command line: `daw insert-bars --bar 5 --count 2`, `daw remove-bars --bar 5 --count 2`.
- Key changes: Edit > Change key from the cursor's bar… changes the key from that bar on. The piano roll's key notes, the timeline header and the score's key signature follow it. Command line: `daw key G --bar 17`, `daw remove-key --bar 17`.
- File > Export score (MusicXML): writes the score in the format notation apps such as MuseScore open. Command line: `daw export musicxml <file>`, and `daw export score <file.png>` for an image.
- File > Print score (Ctrl+P): prints the score laid out for the paper. Choosing "Microsoft Print to PDF" gives a PDF.
- Shift + Space stops playback where it is and leaves the cursor there, so the next play carries on from that point. Space still goes back to where playback started.
- Help > Support development: opens the GitHub Sponsors or Ko-fi page in the browser. The app shows it only in this menu and handles no payment details; every feature stays free.
- Double-click a song file in File Explorer to open it (installer and Microsoft Store versions). If the app is already running, the song opens in that window instead of a second copy of the app.

### Changed

- The Piano sound now rings longer and keeps a quiet tail while a long note is held, instead of dying away after about a second.
- New songs and new tracks now start with the Piano sound instead of Lead. A familiar sound makes it easier to hear which note is which.
- A song now opens in the view and with the track you had when you last closed it. A song opened for the first time starts in the piano roll, ready for placing notes. Before, a song that already had notes always opened in the Arrange view.
- In the piano roll, a new note gets the length of the note you last clicked, resized or drew, as in Logic Pro and FL Studio, and the Note length box follows it. You also set a note's length as you place it by dragging to the right before letting go. The note sounds when you let go, not when you press, and for as long as the note (up to 3 seconds).
- Note length now offers dotted notes (dotted half, quarter and eighth), thirty-second notes and triplets (half, quarter, eighth and sixteenth), so one click places them. Choosing a length the grid does not fit also switches the grid, for example to an eighth-note triplet grid for triplets.
- The keyboard on the left of the piano roll now looks like a piano: black keys are shorter than white keys, and each white key reaches behind its neighboring black keys. Note rows stay where they were.
- New songs are saved as `song name.tkdaw` instead of `song name.tkd.json`, so Windows can tell them apart from other JSON files. The contents are the same JSON as before. Songs saved as `.tkd.json` by version 0.1.0 still open and keep their name.

### Fixed
- The metronome click is now louder and higher, so it can be heard over the notes. Before, it was lost wherever notes were playing.
- Saving Recording settings no longer clears the recent-projects list and the saved view of each song.
- Exported WAV and MP3 files no longer end with several seconds of silence. The extra time kept for reverb is now cut after the last audible sound.

- Pressing Home while the song is playing now jumps back to the start and keeps playing. Before, it only moved the cursor and playback carried on from where it was.
- In English and the other non-Japanese languages, folder paths showed "¥" instead of "\". The app now uses a Latin font for those languages and keeps the Japanese font for Japanese text.
- `daw open` sometimes reported "Error while copying content to a stream" even though the song opened: the app closed the connection before the reply was sent.

## [0.1.0] - 2026-12-13

First release.

### Added

- Piano roll, arrange view with clips, markers, tempo and time-signature changes, chord track and accompaniment from chords, drum grid.
- Built-in synthesizer with 12 sounds and drums, a sampler (your own WAV) and SoundFont (.sf2) sounds.
- Mixer with buses, sends, EQ, compressor, reverb, delay, chorus, drive, filter, limiter and automation.
- Recording: audio tracks from a microphone, notes from a MIDI keyboard or the PC keyboard, metronome, count-in and latency correction.
- Projects: one folder per song (song, history, recordings, exports), start screen, recent projects, save as.
- Import MIDI files and audio files; export WAV, MP3, MIDI and one WAV per track.
- Every change can be undone, also after restarting the app; the history shows who made each change (you or Claude).
- Command line `daw` and an MCP server (`daw mcp`) so that Claude can edit the song while you watch.
- UI in 23 languages; user guide in Japanese and English.
