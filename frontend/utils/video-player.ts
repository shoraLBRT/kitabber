// The pure rules of the video player (E06-07, #128, ADR-0137): the qualities a master playlist lists, which video of
// the page plays by itself and which ones stop as the page scrolls, and the time shown in the controls.

/** One quality of a video from its HLS master playlist (ADR-0135): «720p», its bit rate and its own playlist. */
export interface VideoQuality {
  name: string
  height: number
  bandwidth: number
  url: string
}

/** The share of a video that has to be on screen for it to play by itself; under it, an autoplayed video stops. */
export const autoplayThreshold = 0.5

/** The attributes of an `#EXT-X-STREAM-INF` line: `KEY=value` or `KEY="quoted, value"`, comma separated. */
function attributesOf(line: string): Record<string, string> {
  const attributes: Record<string, string> = {}
  for (const match of line.matchAll(/([A-Z0-9-]+)=("[^"]*"|[^,]*)/g)) {
    const [, key, raw] = match
    attributes[key!] = raw!.startsWith('"') ? raw!.slice(1, -1) : raw!
  }
  return attributes
}

/** A playlist's address next to the master's: an absolute or rooted one stays as it is. */
function resolve(uri: string, master: string): string {
  if (/^[a-z][a-z0-9+.-]*:/i.test(uri) || uri.startsWith('/')) return uri
  return master.replace(/[^/]*(?:[?#].*)?$/, '') + uri
}

/**
 * The qualities of an HLS master playlist, best first; each has a name («720p» from NAME, or the shorter side of
 * RESOLUTION), its bandwidth and its playlist's address resolved against `master`. A playlist that is not a master
 * gives none.
 */
export function parseMasterPlaylist(text: string, master: string): VideoQuality[] {
  const lines = text.split(/\r?\n/).map((line) => line.trim())
  if (lines[0] !== '#EXTM3U') return []
  const qualities: VideoQuality[] = []
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i]!
    if (!line.startsWith('#EXT-X-STREAM-INF:')) continue
    const uri = lines.slice(i + 1).find((next) => next !== '' && !next.startsWith('#'))
    if (!uri) continue
    const attributes = attributesOf(line.slice('#EXT-X-STREAM-INF:'.length))
    const [width, height] = (attributes.RESOLUTION ?? '').split('x').map(Number)
    const side = width && height ? Math.min(width, height) : 0
    const name = attributes.NAME || (side ? `${side}p` : '')
    if (!name || qualities.some((quality) => quality.name === name)) continue
    qualities.push({
      name,
      height: side,
      bandwidth: Number(attributes.BANDWIDTH) || 0,
      url: resolve(uri, master),
    })
  }
  return qualities.sort((a, b) => b.height - a.height || b.bandwidth - a.bandwidth)
}

/** What the page knows about one of its players when it decides which plays. */
export interface PlayerView {
  id: number
  /** The share of the player on screen, 0 to 1. */
  ratio: number
  /** Its top on the page: of two equally visible videos the upper one plays. */
  top: number
  /** A video of a feed, which may play by itself. */
  feed: boolean
  /** It plays, or is about to. */
  playing: boolean
  /** The current playback was started by the page, muted, and not by the person. */
  autoplayed: boolean
  /** The person paused it: it does not start by itself again until it has left the screen. */
  held: boolean
  /** It can play: not a video still being processed, nor one that failed. */
  available: boolean
}

/**
 * Which players start and which stop (ADR-0137): with autoplay allowed, the most visible feed video at least half on
 * screen plays muted — one at a time, the upper one of a tie — unless the person plays one themselves. An autoplayed
 * video stops once less than half of it is on screen or another one takes its turn; a video the person started stops
 * only when it has left the screen.
 */
export function autoplayDecisions(
  players: readonly PlayerView[],
  allowed: boolean,
): { play: number[]; pause: number[] } {
  const pause = players
    .filter((p) => p.playing && (p.autoplayed ? p.ratio < autoplayThreshold : p.ratio === 0))
    .map((p) => p.id)
  const personal = players.some((p) => p.playing && !p.autoplayed && p.ratio > 0)
  const candidates = players.filter(
    (p) => p.feed && p.available && !p.held && p.ratio >= autoplayThreshold && (!p.playing || p.autoplayed),
  )
  const winner =
    allowed && !personal
      ? [...candidates].sort((a, b) => b.ratio - a.ratio || a.top - b.top)[0]?.id
      : undefined
  for (const p of players)
    if (p.playing && p.autoplayed && p.id !== winner && !pause.includes(p.id)) pause.push(p.id)
  const play = winner !== undefined && !players.find((p) => p.id === winner)!.playing ? [winner] : []
  return { play, pause }
}

/** A time of the controls: «1:05», or «1:02:03» from an hour. */
export function formatVideoTime(seconds: number): string {
  const whole = Number.isFinite(seconds) && seconds > 0 ? Math.floor(seconds) : 0
  const h = Math.floor(whole / 3600)
  const m = Math.floor((whole % 3600) / 60)
  const s = String(whole % 60).padStart(2, '0')
  return h ? `${h}:${String(m).padStart(2, '0')}:${s}` : `${m}:${s}`
}
