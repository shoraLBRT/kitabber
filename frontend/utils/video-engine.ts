// How a `video` element plays HLS (E06-07, #128, ADR-0137): a browser that plays HLS itself (Safari) is given the
// playlist's address; another one gets hls.js, a self-hosted dependency loaded only when a video is first played. A
// chosen quality is the quality's own playlist in the first case and hls.js's level in the second; «Авто» is the master.
import type { VideoQuality } from './video-player'

export interface VideoEngine {
  kind: 'native' | 'hls'
  /** Plays `quality`, or lets the player choose by the connection (`null`, «Авто»). */
  setQuality(quality: VideoQuality | null): void
  destroy(): void
}

const hlsType = 'application/vnd.apple.mpegurl'

function nativeEngine(video: HTMLVideoElement, master: string): VideoEngine {
  video.src = master
  return {
    kind: 'native',
    setQuality(quality) {
      const at = video.currentTime
      const resume = !video.paused
      video.src = quality?.url ?? master
      video.addEventListener(
        'loadedmetadata',
        () => {
          video.currentTime = at
        },
        { once: true },
      )
      if (resume) void video.play().catch(() => {})
    },
    destroy() {
      video.removeAttribute('src')
      video.load()
    },
  }
}

/**
 * Attaches the playlist `master` to `video`; null when the browser can play HLS neither way. `onFatal` is told of an
 * error hls.js cannot recover from (a lost network, a broken stream).
 */
export async function attachVideoEngine(
  video: HTMLVideoElement,
  master: string,
  onFatal: () => void,
): Promise<VideoEngine | null> {
  if (video.canPlayType(hlsType)) return nativeEngine(video, master)
  const { default: Hls } = await import('hls.js')
  if (!Hls.isSupported()) return null
  const hls = new Hls({ capLevelToPlayerSize: true, debug: false })
  hls.on(Hls.Events.ERROR, (_event, data) => {
    if (data.fatal) onFatal()
  })
  hls.loadSource(master)
  hls.attachMedia(video)
  return {
    kind: 'hls',
    setQuality(quality) {
      hls.currentLevel = quality
        ? hls.levels.findIndex((level) => level.name === quality.name || level.height === quality.height)
        : -1
    },
    destroy() {
      hls.destroy()
    },
  }
}
