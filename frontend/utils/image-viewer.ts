// The maths of the full-screen image viewer (E06-05, ADR-0134), kept pure so it is tested without a browser: how the
// picture fits the screen, how a zoom keeps the point under the finger or the cursor in place, how far a zoomed
// picture may be moved, how the wheel and a pinch change the scale, and what a finger's swipe means.

/** The picture at its fitted size is scale 1; it is enlarged up to four times. */
export const viewerMinZoom = 1
export const viewerMaxZoom = 4
/** One press of + or − multiplies or divides the scale by this. */
export const zoomStep = 1.5
/** A finger must travel this far, in CSS pixels, for a swipe to page or to close. */
export const swipeThreshold = 60

export interface Point {
  x: number
  y: number
}

export interface ViewerSize {
  width: number
  height: number
}

/** The picture's scale and its offset from the centre of the screen, in CSS pixels. */
export interface ViewState {
  scale: number
  x: number
  y: number
}

export const restingView: ViewState = { scale: 1, x: 0, y: 0 }

/** The picture fitted inside the screen with its proportions, never enlarged past its own size. */
export function fitSize(picture: ViewerSize, stage: ViewerSize): ViewerSize {
  if (picture.width <= 0 || picture.height <= 0 || stage.width <= 0 || stage.height <= 0)
    return { width: 0, height: 0 }
  const factor = Math.min(1, stage.width / picture.width, stage.height / picture.height)
  return { width: picture.width * factor, height: picture.height * factor }
}

export function clampZoom(scale: number): number {
  if (!Number.isFinite(scale)) return viewerMinZoom
  return Math.min(viewerMaxZoom, Math.max(viewerMinZoom, scale))
}

/**
 * Keeps the enlarged picture over the screen: it moves only as far as its edge reaches the screen's edge, and a
 * picture narrower (or lower) than the screen stays centred on that axis. At scale 1 it rests in the centre.
 */
export function clampPan(view: ViewState, fitted: ViewerSize, stage: ViewerSize): ViewState {
  const scale = clampZoom(view.scale)
  const limitX = Math.max(0, (fitted.width * scale - stage.width) / 2)
  const limitY = Math.max(0, (fitted.height * scale - stage.height) / 2)
  const clamp = (value: number, limit: number) => (limit === 0 ? 0 : Math.min(limit, Math.max(-limit, value)))
  return { scale, x: clamp(view.x, limitX), y: clamp(view.y, limitY) }
}

/**
 * The view at `scale` with the point `at` (from the centre of the screen) still over the same spot of the picture:
 * the spot under it is (at − offset) / scale, and it stays under `at` at the new scale.
 */
export function zoomAt(
  view: ViewState,
  scale: number,
  at: Point,
  fitted: ViewerSize,
  stage: ViewerSize,
): ViewState {
  const next = clampZoom(scale)
  const ratio = next / view.scale
  return clampPan(
    { scale: next, x: at.x - (at.x - view.x) * ratio, y: at.y - (at.y - view.y) * ratio },
    fitted,
    stage,
  )
}

/** The scale after one wheel event: smooth for a touchpad, the same feel per line or page as per pixel. */
export function wheelZoom(scale: number, deltaY: number, deltaMode = 0): number {
  const pixels = deltaMode === 1 ? deltaY * 16 : deltaMode === 2 ? deltaY * 800 : deltaY
  return clampZoom(scale * Math.exp(-pixels * 0.002))
}

export function distance(a: Point, b: Point): number {
  return Math.hypot(a.x - b.x, a.y - b.y)
}

export function midpoint(a: Point, b: Point): Point {
  return { x: (a.x + b.x) / 2, y: (a.y + b.y) / 2 }
}

/** The scale of a pinch: the scale at its start times how much the fingers moved apart. */
export function pinchZoom(startScale: number, startDistance: number, currentDistance: number): number {
  if (startDistance <= 0) return clampZoom(startScale)
  return clampZoom((startScale * currentDistance) / startDistance)
}

export type Swipe = 'next' | 'previous' | 'close' | null

/**
 * What a finger moved by (dx, dy) at rest means: sideways past the threshold pages (to the left is the next picture,
 * to the right the previous), down past it closes; anything shorter, upward or mostly diagonal is nothing.
 */
export function swipeOf(dx: number, dy: number, threshold = swipeThreshold): Swipe {
  if (Math.abs(dx) >= threshold && Math.abs(dx) > Math.abs(dy) * 1.5) return dx < 0 ? 'next' : 'previous'
  if (dy >= threshold && dy > Math.abs(dx) * 1.5) return 'close'
  return null
}

/** The picture `step` away from `index` in a set of `count`; paging stops at either end. */
export function pageTo(index: number, step: number, count: number): number {
  if (count <= 0) return 0
  return Math.min(count - 1, Math.max(0, index + step))
}
