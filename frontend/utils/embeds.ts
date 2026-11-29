// The players of the «Эмбед» block (E05-14, ADR-0140). The block keeps the service of the allow list and the content's
// id that the server recognised in the link (Platform.Modules.Editor EmbedLinks); the player's address is built here
// from them, each id checked again by its service's pattern, and is never taken from the document as it stands.
import { t } from '../i18n'

export interface EmbedService {
  /** The service's name as the reader sees it: «Загрузить содержимое YouTube». */
  name: string
  /** The player for `id`, or null when the id does not match the service's pattern. */
  player: (id: string) => string | null
  /** The frame's shape: a video is 16:9; a Telegram post has a height of its own. */
  shape: 'video' | 'post'
}

const youTubeId = /^[A-Za-z0-9_-]{11}$/
const vimeoId = /^[0-9]{1,12}$/
const ruTubeId = /^[0-9a-f]{32}$/
const vkId = /^(-?[0-9]{1,19})_([0-9]{1,19})$/
const telegramId = /^([a-z][a-z0-9_]{3,31})\/([0-9]{1,12})$/

export const embedServices: Record<string, EmbedService> = {
  youtube: {
    name: 'YouTube',
    // Without cookies until the reader plays the video (youtube-nocookie.com), as the link previews (ADR-0138).
    player: (id) => (youTubeId.test(id) ? `https://www.youtube-nocookie.com/embed/${id}` : null),
    shape: 'video',
  },
  rutube: {
    name: 'RuTube',
    player: (id) => (ruTubeId.test(id) ? `https://rutube.ru/play/embed/${id}` : null),
    shape: 'video',
  },
  vk: {
    name: t('post.embedVk'),
    player: (id) => {
      const match = vkId.exec(id)
      return match ? `https://vk.com/video_ext.php?oid=${match[1]}&id=${match[2]}` : null
    },
    shape: 'video',
  },
  telegram: {
    name: 'Telegram',
    // The page Telegram's own post widget puts in its iframe: a plain frame, no script of Telegram on the site.
    player: (id) => {
      const match = telegramId.exec(id)
      return match ? `https://t.me/${match[1]}/${match[2]}?embed=1` : null
    },
    shape: 'post',
  },
  vimeo: {
    name: 'Vimeo',
    player: (id) => (vimeoId.test(id) ? `https://player.vimeo.com/video/${id}?dnt=1` : null),
    shape: 'video',
  },
}

/**
 * The origins of every player above: the page's Content-Security-Policy frames these and nothing else (frame-src,
 * ADR-0141). tests/csp.spec.ts checks that each service's player lies on one of them.
 */
export const embedFrameOrigins: readonly string[] = [
  'https://www.youtube-nocookie.com',
  'https://rutube.ru',
  'https://vk.com',
  'https://t.me',
  'https://player.vimeo.com',
]

/** The service of the allow list named `service`, or null for a card or a service this page does not know. */
export function embedServiceOf(service: string): EmbedService | null {
  return Object.hasOwn(embedServices, service) ? embedServices[service]! : null
}

/** The player of an embed block, or null when the block is not an embed this page can play. */
export function embedPlayerUrl(service: string, id: string): string | null {
  return embedServiceOf(service)?.player(id) ?? null
}

/** The host of a link for a card's caption, without `www.`; the link itself when it does not parse. */
export function linkHost(url: string): string {
  try {
    return new URL(url).hostname.replace(/^www\./, '')
  } catch {
    return url
  }
}

/** The sandbox of an embed's frame (ADR-0140): scripts for the player, its own origin, full screen, its own links. */
export const embedSandbox = 'allow-scripts allow-same-origin allow-presentation allow-popups'

/** What the frame may use: full screen and picture-in-picture for a video, nothing else. */
export const embedAllow = 'fullscreen; picture-in-picture; encrypted-media'
