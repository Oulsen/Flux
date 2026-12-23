/** The times of a replayed recording, as typed and as shown. */

const SECONDS_IN_MINUTE = 60;
const SECONDS_IN_HOUR = 3600;

/** A time typed as 12:34, 1:02:03 or a bare number of seconds, in seconds; null for anything else. */
export function parseTimestamp(text: string): number | null {
  const parts = text.trim().split(':');
  if (parts.length > 3 || !parts.every((part) => /^\d+$/.test(part))) {
    return null;
  }

  // Only the leading part may run past 59: 75:00 is a time, 1:75 is a slip.
  if (parts.slice(1).some((part) => part.length !== 2 || Number(part) >= SECONDS_IN_MINUTE)) {
    return null;
  }

  return parts.reduce((total, part) => total * SECONDS_IN_MINUTE + Number(part), 0);
}

/** Whole seconds as 12:34, or 1:02:03 from an hour on. */
export function formatTimestamp(seconds: number): string {
  const whole = Math.floor(Math.max(0, seconds));
  const hours = Math.floor(whole / SECONDS_IN_HOUR);
  const minutes = Math.floor((whole % SECONDS_IN_HOUR) / SECONDS_IN_MINUTE);
  const two = (value: number): string => value.toString().padStart(2, '0');
  const tail = two(whole % SECONDS_IN_MINUTE);

  return hours > 0 ? `${hours}:${two(minutes)}:${tail}` : `${minutes}:${tail}`;
}
