// The mark of brand/brand.json on its accent colour as a PNG: the picture of a link to a page without its own (E17-01,
// ADR-0207), 1200 by 630 pixels, and the icons of the installed app (E17-03, ADR-0209). Link previews and home screens
// read no SVG; the pictures are drawn from brand.json when first asked for, never kept as files, so a new mark or
// palette changes them with everything else (ADR-0011).
import { crc32, deflateSync } from 'node:zlib'
import brand from '../../../brand/brand.json'
import { shareImageHeight, shareImageWidth } from '../../utils/seo'

type Point = [number, number]
type Segment = [Point, Point]

// The width of the mark's lines, as the favicon and the logo draw them.
const strokeWidth = 3

/** The straight lines of an SVG path of M, L, H and V, absolute or relative, all the brand's mark uses. */
export function pathSegments(path: string): Segment[] {
  const segments: Segment[] = []
  let at: Point = [0, 0]
  for (const [, command, rest] of path.matchAll(/([a-z])([^a-z]*)/gi)) {
    const numbers = (rest!.match(/-?(?:\d+\.?\d*|\.\d+)/g) ?? []).map(Number)
    const relative = command === command!.toLowerCase()
    const kind = command!.toUpperCase()
    if (!'MLHV'.includes(kind))
      throw new Error(`The brand's mark has a path command the picture cannot draw: ${command}`)
    const step = kind === 'H' || kind === 'V' ? 1 : 2
    for (let i = 0; i < numbers.length; i += step) {
      const [x, y] = relative ? at : [0, 0]
      const next: Point =
        kind === 'H'
          ? [x + numbers[i]!, at[1]]
          : kind === 'V'
            ? [at[0], y + numbers[i]!]
            : [x + numbers[i]!, y + numbers[i + 1]!]
      // After its first point, M goes on as L.
      if (kind !== 'M' || i > 0) segments.push([at, next])
      at = next
    }
  }
  return segments
}

function distance([px, py]: Point, [[ax, ay], [bx, by]]: Segment): number {
  const [dx, dy] = [bx - ax, by - ay]
  const length = dx * dx + dy * dy
  const along = length === 0 ? 0 : Math.max(0, Math.min(1, ((px - ax) * dx + (py - ay) * dy) / length))
  return Math.hypot(px - ax - along * dx, py - ay - along * dy)
}

const rgb = (hex: string) => [1, 3, 5].map((i) => Number.parseInt(hex.slice(i, i + 2), 16))

function chunk(type: string, data: Buffer): Buffer {
  const body = Buffer.concat([Buffer.from(type, 'latin1'), data])
  const out = Buffer.alloc(body.length + 8)
  out.writeUInt32BE(data.length, 0)
  body.copy(out, 4)
  out.writeUInt32BE(crc32(body), body.length + 4)
  return out
}

/** The picture of a link. */
export const drawShareImage = () => drawMark(shareImageWidth, shareImageHeight, 480)

/**
 * The icon of the installed app: a square filled to its edges, the mark drawn as on the favicon. Android and iOS cut the
 * corners themselves, and Android may cut a circle: the mark stays inside it (tests/pwa/manifest.spec.ts).
 */
export const drawAppIcon = (size: number) => drawMark(size, size, size)

/** The mark, `side` pixels big, in the middle of a picture as a PNG file. */
function drawMark(width: number, height: number, side: number): Buffer {
  const { mark, palette } = brand
  const [minX, minY, boxWidth, boxHeight] = mark.viewBox.split(' ').map(Number) as [
    number,
    number,
    number,
    number,
  ]
  const scale = side / Math.max(boxWidth, boxHeight)
  const segments = mark.strokes.flatMap(pathSegments)
  const [back, line] = [rgb(palette.light.accent), rgb(palette.light.onAccent)]

  // Rows of RGB pixels, each after its filter byte (0, none).
  const rows = Buffer.alloc(height * (1 + width * 3))
  for (let y = 0; y < height; y++)
    for (let x = 0; x < width; x++) {
      // The pixel's centre in the units of the mark, the mark in the middle of the picture.
      const point: Point = [
        (x + 0.5 - width / 2) / scale + minX + boxWidth / 2,
        (y + 0.5 - height / 2) / scale + minY + boxHeight / 2,
      ]
      const inMark = point[0] > minX && point[0] < minX + boxWidth
      const away = inMark ? Math.min(...segments.map((segment) => distance(point, segment))) : Infinity
      // How much of the pixel the line covers: smooth edges one pixel wide.
      const covered = Math.max(0, Math.min(1, (strokeWidth / 2 - away) * scale + 0.5))
      for (let c = 0; c < 3; c++)
        rows[y * (1 + width * 3) + 1 + x * 3 + c] = Math.round(back[c]! + (line[c]! - back[c]!) * covered)
    }

  const header = Buffer.alloc(13)
  header.writeUInt32BE(width, 0)
  header.writeUInt32BE(height, 4)
  header.set([8, 2, 0, 0, 0], 8) // 8 bits a channel, RGB, no interlace.
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk('IHDR', header),
    chunk('IDAT', deflateSync(rows, { level: 9 })),
    chunk('IEND', Buffer.alloc(0)),
  ])
}
