// @vitest-environment node
// E17-01 (#196, ADR-0207): the picture of a link to a page without its own is a PNG of the brand's mark, drawn from
// brand.json, 1200 by 630 as the tags say.
import { inflateSync } from 'node:zlib'
import { describe, expect, it } from 'vitest'
import brand from '../../../brand/brand.json'
import { drawShareImage, pathSegments } from '../../server/utils/share-image'

describe('the brand’s picture of a link', () => {
  it('is a 1200 by 630 PNG of the mark in the brand’s colours', () => {
    const png = drawShareImage()
    expect(png.subarray(1, 4).toString('latin1')).toBe('PNG')
    expect([png.readUInt32BE(16), png.readUInt32BE(20)]).toEqual([1200, 630])
    const length = png.readUInt32BE(33)
    expect(png.subarray(37, 41).toString('latin1')).toBe('IDAT')
    const rows = inflateSync(png.subarray(41, 41 + length))
    const pixel = (x: number, y: number) =>
      `#${rows.subarray(y * 3601 + 1 + x * 3, y * 3601 + 4 + x * 3).toString('hex')}`.toUpperCase()
    expect(pixel(0, 0)).toBe(brand.palette.light.accent)
    // Every line of the mark starts and ends in the colour of its lines: 15 pixels a unit around the centre.
    for (const [from, to] of brand.mark.strokes.flatMap(pathSegments))
      for (const [x, y] of [from, to])
        expect(pixel(600 + (x - 16) * 15, 315 + (y - 16) * 15)).toBe(brand.palette.light.onAccent)
  })

  it('reads straight paths and refuses a curve rather than drawing a wrong mark', () => {
    expect(pathSegments('M1 2h3v-4L0 0')).toEqual([
      [
        [1, 2],
        [4, 2],
      ],
      [
        [4, 2],
        [4, -2],
      ],
      [
        [4, -2],
        [0, 0],
      ],
    ])
    expect(() => pathSegments('M0 0C1 1 2 2 3 3')).toThrow()
  })
})
