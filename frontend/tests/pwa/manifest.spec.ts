// @vitest-environment node
// E17-03 (#198, ADR-0209): what browsers need to install the site: the manifest from brand.json, icons of the sizes it
// names, the mark inside the circle Android may cut, and the colour of the status bar.
import { inflateSync } from 'node:zlib'
import { describe, expect, it } from 'vitest'
import brand from '../../../brand/brand.json'
import { drawAppIcon } from '../../server/utils/share-image'
import { appIconPath, appIconSizes, themeColorMeta, webManifest } from '../../utils/web-manifest'

describe('the web app manifest', () => {
  it('has what Android needs to install the site, with the name and colours of the brand', () => {
    const manifest = webManifest()
    expect(manifest).toMatchObject({
      id: '/',
      name: brand.name,
      short_name: brand.name,
      description: brand.tagline,
      lang: 'ru',
      start_url: '/',
      scope: '/',
      display: 'standalone',
      background_color: brand.palette.light.background,
      theme_color: brand.palette.light.surface,
    })
    for (const purpose of ['any', 'maskable'])
      expect(manifest.icons.filter((icon) => icon.purpose === purpose)).toEqual(
        ([192, 512] as const).map((size) => ({
          src: appIconPath(size),
          sizes: `${size}x${size}`,
          type: 'image/png',
          purpose,
        })),
      )
  })
})

describe('the icons of the app', () => {
  it.each(appIconSizes)(
    'are drawn %i pixels big, filled to the edges, the mark in the safe circle',
    (size) => {
      const png = drawAppIcon(size)
      expect(png.subarray(1, 4).toString('latin1')).toBe('PNG')
      expect([png.readUInt32BE(16), png.readUInt32BE(20)]).toEqual([size, size])
      const rows = inflateSync(png.subarray(41, 41 + png.readUInt32BE(33)))
      const row = 1 + size * 3
      const back = brand.palette.light.accent.slice(1).toLowerCase()
      let marked = 0
      let outside = 0
      for (let y = 0; y < size; y++)
        for (let x = 0; x < size; x++) {
          if (rows.toString('hex', y * row + 1 + x * 3, y * row + 4 + x * 3) === back) continue
          marked++
          // The safe zone of a maskable icon: a circle with a radius of 40% of the side.
          if (Math.hypot(x + 0.5 - size / 2, y + 0.5 - size / 2) > size * 0.4) outside++
        }
      expect(marked).toBeGreaterThan(size)
      expect(outside).toBe(0)
    },
  )
})

describe('the colour of the status bar', () => {
  const colours = (choice: 'system' | 'light' | 'dark') => themeColorMeta(choice).map((meta) => meta.content)
  const { light, dark } = brand.palette

  it('follows the system, or the theme chosen on the site whatever the system has', () => {
    expect(themeColorMeta('system').map((meta) => meta.media)).toEqual([
      '(prefers-color-scheme: light)',
      '(prefers-color-scheme: dark)',
    ])
    expect(colours('system')).toEqual([light.surface, dark.surface])
    expect(colours('light')).toEqual([light.surface, light.surface])
    expect(colours('dark')).toEqual([dark.surface, dark.surface])
  })
})
