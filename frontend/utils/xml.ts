// Text inside XML: the sitemap and the RSS feeds (E17-02, ADR-0208) are written as strings, and everything people wrote
// goes through here.

// What XML 1.0 does not allow even escaped: the control characters, halves of surrogate pairs, U+FFFE and U+FFFF. One
// of them makes the whole file unreadable.
// eslint-disable-next-line no-control-regex
const forbidden = /[\u0000-\u0008\u000B\u000C\u000E-\u001F\uFFFE\uFFFF]|\p{Surrogate}/gu

const entities: Record<string, string> = {
  '&': '&amp;',
  '<': '&lt;',
  '>': '&gt;',
  '"': '&quot;',
  "'": '&#39;',
}

/** The text as XML content or an attribute's value; the characters XML cannot hold are dropped. */
export function escapeXml(text: string): string {
  return text.replace(forbidden, '').replace(/[&<>"']/g, (character) => entities[character]!)
}
