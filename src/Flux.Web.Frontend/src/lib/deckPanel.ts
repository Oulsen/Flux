/*
 * The deck panel's arithmetic: what to call the track, which beat of its bar the deck is
 * on and how long it has left, from the deck's frame and the track's grid and waveform.
 * Apart from the component for the reason `waveform.ts` is: a count one beat off or a
 * remaining time a minute out looks as sure of itself as a right one.
 */

import { UNKNOWN } from './format.ts';
import type { DeckData } from './protocol.ts';
import { beatAt, type DeckTrack } from './waveform.ts';

/** rekordbox counts its bars in fours, whatever Flux's quantum is. */
const BEATS_PER_BAR = 4;

/**
 * Whether the deck belongs on the stage while `source` drives the beat. The deck is
 * rekordbox's, and so are the beats Link brings; following the audio input or a tap, the
 * room may be playing something else altogether, and a track named there would be taken
 * for what is heard.
 */
export function showsDeck(source: string | null): boolean {
  return source === 'rekordbox' || source === 'link';
}

/** What the panel calls the track, and whether that is a stand-in for a title nobody could read. */
export interface TrackName {
  text: string;
  /** `title` is the title; `file` is the audio file's name; `none` is neither. */
  kind: 'title' | 'file' | 'none';
}

export function trackName(deck: DeckData): TrackName {
  if (deck.title) {
    return { text: deck.title, kind: 'title' };
  }

  return deck.fileName ? { text: deck.fileName, kind: 'file' } : { text: 'unknown track', kind: 'none' };
}

/**
 * The track's length at normal speed, from how many columns its waveform has: the
 * analysis files carry no length of their own, and a waveform runs the whole track (see
 * `docs/rekordbox-anlz.md`). Null without a waveform, since the beatgrid can stop well
 * short of the end.
 */
export function trackLengthMs(track: DeckTrack): number | null {
  if (track.entriesPerSecond <= 0) {
    return null;
  }

  const columns = track.lowMidHigh.length > 0 ? track.lowMidHigh.length / 3 : track.heightRgb.length / 4;
  return columns > 0 ? (columns / track.entriesPerSecond) * 1000 : null;
}

/**
 * Track time still to play, as the deck counts it: at normal speed, whatever the pitch.
 * Null when the length is not known.
 */
export function timeLeftMs(track: DeckTrack, positionMs: number): number | null {
  const length = trackLengthMs(track);
  return length === null ? null : Math.min(length, Math.max(0, length - positionMs));
}

/**
 * Where in its bar the deck is, 1 to 4, by the track's own grid. Past the grid's last
 * beat it counts on. Null before the first beat and with too little grid to say.
 */
export function beatInBar(track: DeckTrack, positionMs: number): number | null {
  const count = track.beatTimesMs.length;
  if (count < 2) {
    return null;
  }

  const beat = Math.floor(beatAt(track.beatTimesMs, positionMs));
  if (beat < 0) {
    return null;
  }

  const last = Math.min(beat, count - 1);
  const inBar = track.beatsInBar[last];
  return inBar === undefined ? null : ((inBar - 1 + beat - last) % BEATS_PER_BAR) + 1;
}

/** `m:ss`, rounded up so that 0:00 means the track has ended. */
export function formatTimeLeft(ms: number | null): string {
  if (ms === null || !Number.isFinite(ms)) {
    return UNKNOWN;
  }

  const seconds = Math.ceil(Math.max(0, ms) / 1000);
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}
