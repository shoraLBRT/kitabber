// https://nuxt.com/docs/api/configuration/nuxt-config
import { fileURLToPath } from 'node:url'
import brand from '../brand/brand.json'
import { faviconHref } from '../brand/favicon'
import { locale } from './i18n/config'
import { installPromptScript } from './utils/app-banner'
import { appIconPath, manifestPath } from './utils/web-manifest'

export default defineNuxtConfig({
  compatibilityDate: '2026-11-01',
  devtools: { enabled: false },
  modules: ['@nuxt/eslint'],
  typescript: {
    strict: true,
  },
  // Design tokens as CSS custom properties, generated from brand/ (ADR-0012); the Arabic face of content (ADR-0068).
  css: [
    fileURLToPath(new URL('../brand/tokens.css', import.meta.url)),
    '~/assets/fonts.css',
    '~/assets/base.css',
  ],
  app: {
    head: {
      // The language of the page is the locale of the dictionaries (E02-10, ADR-0063).
      htmlAttrs: { lang: locale },
      title: brand.name,
      // viewport-fit=cover lets the phone shell lay out under the notch and keep clear of it through the safe-area
      // insets (E02-06).
      viewport: 'width=device-width, initial-scale=1, viewport-fit=cover',
      // The site's own description; a post, a blog and a topic give theirs (E17-01, ADR-0207).
      meta: [
        { name: 'description', content: brand.tagline },
        { property: 'og:site_name', content: brand.name },
        // The name under the icon on the home screen of iOS (E17-03, ADR-0209).
        { name: 'apple-mobile-web-app-title', content: brand.name },
      ],
      // The site installs as an app: the manifest for Android and desktops, the icon iOS takes (E17-03, ADR-0209).
      link: [
        { rel: 'icon', type: 'image/svg+xml', href: faviconHref() },
        { rel: 'manifest', href: manifestPath },
        { rel: 'apple-touch-icon', sizes: '180x180', href: appIconPath(180) },
      ],
      // Keeps the browser's offer to install the site until the app starts (#591, ADR-0229).
      script: [{ innerHTML: installPromptScript }],
    },
  },
  // The API origin for plugins/api.ts: apiBase (NUXT_API_BASE) for server rendering, which reaches the API inside
  // the network; public.apiBase (NUXT_PUBLIC_API_BASE) for the browser, '' for the same origin behind the proxy.
  // Sign-in (E18-02, ADR-0018): the provider and this client (NUXT_OIDC_ISSUER, NUXT_OIDC_CLIENT_ID,
  // NUXT_OIDC_REDIRECT_URI), the key of the session cookies (NUXT_SESSION_PASSWORD) and the Redis of the sessions
  // (NUXT_SESSION_REDIS_URL and NUXT_SESSION_REDIS_PASSWORD, ADR-0024; memory without it); server-side only.
  runtimeConfig: {
    apiBase: '',
    oidc: { issuer: '', clientId: 'web', redirectUri: '' },
    sessionPassword: '',
    sessionRedisUrl: '',
    sessionRedisPassword: '',
    // The Content-Security-Policy of the pages (#497, ADR-0141): NUXT_CSP_MODE enforce | report-only | off, and
    // NUXT_CSP_IMAGE_ORIGINS, more origins of pictures (imgproxy on an origin of its own) through commas.
    csp: { mode: 'enforce', imageOrigins: '' },
    // The flags of features come from the API on every page load (E01-14, ADR-0125: plugins/feature-flags.server.ts).
    // siteUrl (NUXT_PUBLIC_SITE_URL) is the one address of the site in canonical links, the sitemap and RSS (ADR-0208);
    // '' takes the address of the request.
    // telegramBot (NUXT_PUBLIC_TELEGRAM_BOT) is the platform bot's username without «@», named in the channel wizard
    // (E19-20); '' names it «бот платформы».
    public: { apiBase: '', siteUrl: '', telegramBot: '' },
  },
  // `nuxt dev` signs in at the API of `dotnet run` (backend/src/Api, launchSettings.json); its key is made at start.
  // The realtime hub (E01-11) and the API calls of the browser (registration, E03-01) are reached on the same origin, as
  // behind the stand's proxy: the dev server forwards them. Cookies ignore the port, so the provider's session set
  // through /api is sent to the provider at :5103 too.
  $development: {
    runtimeConfig: {
      apiBase: 'http://localhost:5103',
      oidc: { issuer: 'http://localhost:5103/', redirectUri: 'http://localhost:3000/auth/callback' },
      // Vite's dev server runs code the policy would block; the e2e run checks the policy on the production build.
      csp: { mode: 'off' },
    },
    nitro: {
      devProxy: {
        '/hubs': { target: 'http://localhost:5103/hubs', ws: true },
        '/api': { target: 'http://localhost:5103/api' },
      },
    },
  },
  // brand/ (ADR-0011) lies outside the app; let the dev server read it.
  vite: {
    server: { fs: { allow: [fileURLToPath(new URL('../brand', import.meta.url))] } },
    // Common chunks of the browser bundle under 20 KB are inlined into the chunks that import them (ADR-0261; Rolldown
    // since Nuxt 4, #694). Inlining needs the entries' export signatures free, which only the browser bundle allows.
    $client: {
      build: {
        rolldownOptions: {
          preserveEntrySignatures: false,
          output: { codeSplitting: { experimentalInlineCommonChunks: { maxSize: 20_000 } } },
        },
      },
    },
  },
})
