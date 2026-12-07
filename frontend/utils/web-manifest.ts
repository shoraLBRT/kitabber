// What makes the site an app on the home screen (E17-03, spec.md §6, ADR-0209): the web app manifest, the addresses of
// its icons and the colour of the status bar. The name, the colours and the mark come from brand/brand.json (ADR-0011).
// nuxt.config.ts imports this file, so the paths here are relative.
import brand from '../../brand/brand.json'
import { locale } from '../i18n/config'

export const manifestPath = '/manifest.webmanifest'

/** The sides of the icons in pixels: 180 for iOS, 192 and 512 for Android and desktops. */
export const appIconSizes = [180, 192, 512] as const

export const appIconPath = (size: (typeof appIconSizes)[number]) => `/app-icons/${size}.png`

export function webManifest() {
  // The same picture as it is and for a mask: it is filled to the edges and the mark is inside the safe circle.
  const icons = ([192, 512] as const).flatMap((size) =>
    ['any', 'maskable'].map((purpose) => ({
      src: appIconPath(size),
      sizes: `${size}x${size}`,
      type: 'image/png',
      purpose,
    })),
  )
  return {
    // The app's identity: with it the start address may change later and stay the same app.
    id: '/',
    name: brand.name,
    short_name: brand.name,
    description: brand.tagline,
    lang: locale,
    start_url: '/',
    scope: '/',
    display: 'standalone',
    background_color: brand.palette.light.background,
    theme_color: brand.palette.light.surface,
    icons,
  }
}

/** `<meta name="theme-color">` of the theme: the header's colour, by the system's theme or the one chosen on the site. */
export function themeColorMeta(choice: 'system' | 'light' | 'dark') {
  return (['light', 'dark'] as const).map((system) => ({
    name: 'theme-color',
    media: `(prefers-color-scheme: ${system})`,
    content: brand.palette[choice === 'system' ? system : choice].surface,
  }))
}
