// Which video of the page plays (E06-07, #128, ADR-0137). Every player registers here; one IntersectionObserver tells
// how much of each is on screen, and utils/video-player.ts decides: the most visible feed video plays muted while it is
// in view, one at a time, unless the person asked otherwise. Autoplay needs the account's setting «Проигрывать видео в
// лентах сразу, без звука» (Preferences, FeedPreferencesView.autoplayVideo): a guest has it on; a signed-in person's is
// known once the settings are read (null until then, and nothing plays by itself). `prefers-reduced-motion: reduce`
// turns autoplay off as well.
import { ref, watch } from 'vue'
import { autoplayDecisions, type PlayerView } from '../utils/video-player'

/** One registered player: what it is, and how the page starts and stops it. */
export interface AutoplayPlayer {
  view(): Omit<PlayerView, 'id' | 'ratio' | 'top'>
  /** Starts it muted, as the page does. */
  start(): void
  /** Stops it, as the page does. */
  stop(): void
  /** It has left the screen: a pause of the person's no longer holds it. */
  left(): void
}

const setting = ref<boolean | null>(null)

/** The account's setting as it is read or saved; `true` for a guest. */
export function adoptAutoplaySetting(value: boolean | null): void {
  setting.value = value
}

/** Whether videos of a feed may start by themselves now: the setting is on and motion is not reduced. */
export function autoplayAllowed(): boolean {
  if (setting.value !== true) return false
  if (typeof window === 'undefined' || typeof window.matchMedia !== 'function') return true
  return !window.matchMedia('(prefers-reduced-motion: reduce)').matches
}

/** The setting, for the players to show it (`data-autoplay`). */
export const autoplaySetting = setting

interface Entry {
  player: AutoplayPlayer
  element: Element
  ratio: number
}

const entries = new Map<number, Entry>()
let observer: IntersectionObserver | null = null
let nextId = 1

function decide(): void {
  const views: PlayerView[] = [...entries].map(([id, entry]) => ({
    ...entry.player.view(),
    id,
    ratio: entry.ratio,
    top: entry.element.getBoundingClientRect().top + window.scrollY,
  }))
  const { play, pause } = autoplayDecisions(views, autoplayAllowed())
  for (const id of pause) entries.get(id)?.player.stop()
  for (const id of play) entries.get(id)?.player.start()
}

function observe(records: IntersectionObserverEntry[]): void {
  for (const record of records) {
    for (const entry of entries.values()) {
      if (entry.element !== record.target) continue
      entry.ratio = record.isIntersecting ? record.intersectionRatio : 0
      if (entry.ratio === 0) entry.player.left()
    }
  }
  decide()
}

watch(setting, () => {
  if (entries.size) decide()
})

/** Registers a player drawn in `element`; the function given back removes it. */
export function registerVideoPlayer(element: Element, player: AutoplayPlayer): () => void {
  const id = nextId++
  entries.set(id, { player, element, ratio: 0 })
  if (typeof IntersectionObserver === 'function') {
    observer ??= new IntersectionObserver(observe, { threshold: [0, 0.25, 0.5, 0.75, 1] })
    observer.observe(element)
  }
  return () => {
    observer?.unobserve(element)
    entries.delete(id)
  }
}

/** The person played `element`'s video: every other one stops. */
export function claimPlayback(element: Element): void {
  for (const entry of entries.values()) if (entry.element !== element) entry.player.stop()
}

/** Asks again which videos play: after a player's state changed (it became ready, or the person paused it). */
export function reconsiderAutoplay(): void {
  if (entries.size && typeof window !== 'undefined') decide()
}
