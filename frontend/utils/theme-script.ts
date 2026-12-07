// Applies the theme remembered in this browser (composables/useTheme.ts) before the first paint (E02-08, ADR-0210). It
// runs inline in the head: of the pages whose theme the server does not know (plugins/theme.server.ts, with the page's
// nonce) and of the page «Нет подключения» (server/utils/offline-page.ts). Without a saved choice, or with the storage
// blocked, it does nothing and prefers-color-scheme decides.
export const themeScript = `try {
  const theme = localStorage.getItem('theme')
  if (theme === 'light' || theme === 'dark') document.documentElement.dataset.theme = theme
} catch {}`
