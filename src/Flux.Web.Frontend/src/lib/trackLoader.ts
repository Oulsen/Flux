/*
 * A followed track's waveform and grid, fetched once however many parts of the page draw
 * from it: the strip and the deck panel both need it, and it is several hundred kilobytes.
 */

import type { TrackData } from './protocol.ts';
import { decodeTrack, type DeckTrack } from './waveform.ts';

/**
 * How long to wait before asking again for a track that did not arrive. Flux's own
 * number: soon enough after a restart or a dropped Wi-Fi that the page fills in while
 * the track is still playing, rare enough not to matter to anyone.
 */
export const RETRY_MS = 2000;

/**
 * How long a request may go without a byte arriving. Flux's own number. A connection that
 * died without a word would otherwise be waited for until the browser gives up on it, and a
 * limit on the whole request would cut a slow phone off every time, a little before the end.
 */
const QUIET_MS = 10_000;

/** Asks for one track; null when it is not to be had. */
export type TrackRequest = (id: string) => Promise<DeckTrack | null>;

/**
 * `request` with one answer kept: the last id asked for, in flight or arrived. A failed
 * ask is forgotten, so the next one goes out again. Only one deck is followed, so there
 * is never a second id worth keeping.
 */
export function sharing(request: TrackRequest): TrackRequest {
  let held: { id: string; answer: Promise<DeckTrack | null> } | null = null;

  return (id) => {
    if (held?.id === id) {
      return held.answer;
    }

    const answer = request(id)
      .catch(() => null)
      .then((track) => {
        if (track === null && held?.answer === answer) {
          held = null;
        }

        return track;
      });
    held = { id, answer };
    return answer;
  };
}

/** The response for an id never changes, so the browser may keep it for good. */
export async function requestTrack(id: string, quietMs: number = QUIET_MS): Promise<DeckTrack | null> {
  const dead = new AbortController();
  const giveUp = (): void => dead.abort();
  let quiet = setTimeout(giveUp, quietMs);

  const heard = new TransformStream<Uint8Array<ArrayBuffer>, Uint8Array<ArrayBuffer>>({
    transform(chunk, onward) {
      clearTimeout(quiet);
      quiet = setTimeout(giveUp, quietMs);
      onward.enqueue(chunk);
    },
  });

  try {
    const response = await fetch(`/api/track/${encodeURIComponent(id)}`, { signal: dead.signal });

    if (!response.ok || response.body === null) {
      return null;
    }

    return decodeTrack((await new Response(response.body.pipeThrough(heard)).json()) as TrackData);
  } finally {
    clearTimeout(quiet);
  }
}

const shared = sharing((id) => requestTrack(id));

/**
 * Hands the track `id` names to `arrived` once it is here, asking again while it is not:
 * Flux restarting, the Wi-Fi gone, the deck changed between the frame and the request.
 * The id alone never changes for the same track, so nothing else would ask again.
 * Returns how to stop, after which `arrived` is not called.
 */
export function followTrack(
  id: string,
  arrived: (track: DeckTrack) => void,
  request: TrackRequest = shared,
  retryMs: number = RETRY_MS,
): () => void {
  let stopped = false;
  let retry: ReturnType<typeof setTimeout> | undefined;

  const load = (): void => {
    void request(id).then((track) => {
      if (stopped) {
        return;
      }

      if (track === null) {
        retry = setTimeout(load, retryMs);
      } else {
        arrived(track);
      }
    });
  };

  load();

  return () => {
    stopped = true;
    clearTimeout(retry);
  };
}
