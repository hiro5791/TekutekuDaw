# Changelog

All notable changes to Tekuteku DAW are documented in this file.
The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project uses [Semantic Versioning](https://semver.org/).
The release workflow uses the section for the tagged version as the release notes and fails if the section is missing.

## [Unreleased]

### Added

- Help > Support development: opens the GitHub Sponsors or Ko-fi page in the browser. The app shows it only in this menu and handles no payment details; every feature stays free.

### Changed

- The keyboard on the left of the piano roll now looks like a piano: black keys are shorter than white keys, and each white key reaches behind its neighboring black keys. Note rows stay where they were.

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
