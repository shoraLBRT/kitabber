// The page the service worker shows when the site cannot be reached (E17-03, ADR-0209, utils/shell-worker.ts): the header
// with the logo, what happened and «Повторить». One file with nothing to load and nothing of a person in it; it comes
// up at the address that did not open, so «Повторить» and the return of the network load that address.
import { createHash } from 'node:crypto'
import brand from '../../../brand/brand.json'
import { faviconHref } from '../../../brand/favicon'
import { tokensCss } from '../../../brand/tokens'
import { t } from '../../i18n'
import { locale } from '../../i18n/config'
import { themeColorMeta } from '../../utils/web-manifest'
import { escapeXml } from '../../utils/xml'

export const offlinePagePath = '/offline.html'

// The theme chosen on the site (composables/useTheme.ts) and the reload when the network is back.
const script = `try {
  const theme = localStorage.getItem('theme')
  if (theme === 'light' || theme === 'dark') document.documentElement.dataset.theme = theme
} catch {}
addEventListener('online', () => location.reload())`

const css = `${tokensCss()}
body { margin: 0; background: var(--color-background); color: var(--color-text); font: var(--font-size-md)/1.5 var(--font-family-sans); }
header { display: flex; align-items: center; gap: var(--space-2); padding: var(--space-3) var(--space-4); padding-top: calc(var(--space-3) + env(safe-area-inset-top)); background: var(--color-surface); font-weight: var(--font-weight-bold); }
main { max-width: 30rem; margin: 0 auto; padding: 15vh var(--space-4) var(--space-4); text-align: center; }
h1 { margin: 0 0 var(--space-2); font-size: var(--font-size-xl); }
p { margin: 0 0 var(--space-4); color: var(--color-muted); }
a { display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--space-4); border-radius: var(--radius-md); background: var(--color-accent); color: var(--color-on-accent); text-decoration: none; }
a:focus-visible { outline: 2px solid var(--color-text); outline-offset: 2px; }`

const sha256 = (text: string) => createHash('sha256').update(text)

/** The page runs its one script and its styles and loads nothing; only the site's own preview of a post frames it. */
export const offlinePageCsp = [
  "default-src 'none'",
  `script-src 'sha256-${sha256(script).digest('base64')}'`,
  "style-src 'unsafe-inline'",
  'img-src data:',
  "frame-ancestors 'self'",
  "base-uri 'none'",
  "form-action 'none'",
].join('; ')

export const offlinePage = `<!DOCTYPE html>
<html lang="${locale}">
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover">
<meta name="robots" content="noindex">
${themeColorMeta('system')
  .map(({ name, media, content }) => `<meta name="${name}" media="${media}" content="${content}">`)
  .join('\n')}
<title>${escapeXml(`${t('offlinePage.title')} — ${brand.name}`)}</title>
<link rel="icon" type="image/svg+xml" href="${faviconHref()}">
<style>${css}</style>
<script>${script}</script>
</head>
<body>
<header><img src="${faviconHref()}" width="32" height="32" alt="">${escapeXml(brand.name)}</header>
<main>
<h1>${escapeXml(t('offlinePage.title'))}</h1>
<p>${escapeXml(t('offlinePage.text'))}</p>
<a href="">${escapeXml(t('common.retry'))}</a>
</main>
</body>
</html>
`

/** Changes with the page and its policy, and so does the worker that keeps them. */
export const offlinePageVersion = sha256(offlinePageCsp + offlinePage)
  .digest('hex')
  .slice(0, 16)
