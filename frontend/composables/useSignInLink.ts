// «Войти» of the shell (#341, ADR-0032): the header's on the desktop, the «Меню» screen's on a phone. It stays a real
// link to the site's sign-in that comes back to this page, so it works before the hydration, without JavaScript and in
// a new tab; a plain press opens the sign-in window over the page instead.
import { computed } from 'vue'
import { isSignInPage, loginPath, signInPath } from '../utils/navigation'

export function useSignInLink() {
  const route = useRoute()
  const authWindow = useAuthWindow()

  // The pages of the sign-in itself already show the form, and coming back to them signed in would make no sense:
  // there the link stays a plain one and leads home. The server never sees the hash, so the address goes without it.
  const href = computed(() =>
    isSignInPage(route.path) ? loginPath : signInPath(route.fullPath.split('#')[0]!),
  )

  function open(event: MouseEvent): void {
    if (event.defaultPrevented || event.button !== 0) return
    if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
    if (isSignInPage(route.path)) return
    event.preventDefault()
    // Safari does not focus a pressed link, and the closed window gives the focus back to what had it.
    if (event.currentTarget instanceof HTMLElement) event.currentTarget.focus()
    authWindow.value = { open: true, mode: 'sign-in' }
  }

  return { href, open }
}
