/**
 * The address as it is read aloud or typed: no scheme, no key and no trailing slash.
 *
 * The phone address the server sends carries the page key as a query, because that is what
 * lets a camera open the page signed in. The key is a password for the room's lights, so it
 * stays in the code and never reaches the text under it, where it could be read off a screen
 * or a screenshot.
 */
export function readableAddress(url: string): string {
  return url
    .replace(/^https?:\/\//, '')
    .replace(/[?#].*$/, '')
    .replace(/\/$/, '');
}
