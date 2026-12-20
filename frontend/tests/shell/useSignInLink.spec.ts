// #341 (ADR-0032): «Войти» of the shell is a real link to the sign-in that comes back to this page, and a plain press
// opens the sign-in window instead. The whole sign-in, with the window and without JavaScript, is e2e/sign-in.spec.ts.
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, ref } from 'vue'
import ShellHeader from '../../components/shell/ShellHeader.vue'
import ShellLayout from '../../components/shell/ShellLayout.vue'
import ShellMenuScreen from '../../components/shell/ShellMenuScreen.vue'
import { useSignInLink } from '../../composables/useSignInLink'
import { global } from './fixtures'

let wrapper: ReturnType<typeof mount> | undefined
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.unstubAllGlobals()
})

function mountLink(fullPath: string) {
  const state = ref<{ open: boolean; mode: string; action?: string }>({
    open: false,
    mode: 'registration',
    action: 'like:post:1',
  })
  vi.stubGlobal('useRoute', () => ({ path: fullPath.split(/[?#]/)[0], fullPath }))
  vi.stubGlobal('useAuthWindow', () => state)
  const Host = defineComponent({
    setup() {
      const { href, open } = useSignInLink()
      return () => h('a', { href: href.value, onClick: open }, 'Войти')
    },
  })
  wrapper = mount(Host, { attachTo: document.body })
  return { link: wrapper.get('a').element as HTMLAnchorElement, state }
}

function press(element: Element, init: MouseEventInit = {}) {
  const event = new MouseEvent('click', { bubbles: true, cancelable: true, ...init })
  // jsdom cannot follow a link: what the page did with the press is read before it is stopped.
  let taken = false
  document.addEventListener(
    'click',
    (e) => {
      taken = e.defaultPrevented
      e.preventDefault()
    },
    { once: true },
  )
  element.dispatchEvent(event)
  return taken
}

describe('useSignInLink', () => {
  it('leads to the sign-in that comes back to this page, its query included and without the hash', () => {
    const { link } = mountLink('/rating?period=week&x=1#top')
    expect(link.getAttribute('href')).toBe('/auth/sign-in?returnTo=%2Frating%3Fperiod%3Dweek%26x%3D1')
  })

  it('opens the window on a plain press, with no action to repeat, and focuses the link for the way back', () => {
    const { link, state } = mountLink('/new')
    expect(press(link)).toBe(true)
    expect(state.value).toEqual({ open: true, mode: 'sign-in' })
    expect(document.activeElement).toBe(link)
  })

  it.each([{ ctrlKey: true }, { metaKey: true }, { shiftKey: true }, { altKey: true }, { button: 1 }])(
    'leaves a press for another tab or window to the browser: %o',
    (init) => {
      const { link, state } = mountLink('/new')
      expect(press(link, init)).toBe(false)
      expect(state.value.open).toBe(false)
    },
  )

  it.each(['/login?ReturnUrl=%2Fconnect%2Fauthorize', '/register', '/login/'])(
    'stays a plain link to the home page on %s, which shows the form itself',
    (path) => {
      const { link, state } = mountLink(path)
      expect(link.getAttribute('href')).toBe('/auth/sign-in')
      expect(press(link)).toBe(false)
      expect(state.value.open).toBe(false)
    },
  )
})

describe('«Войти» of the shell', () => {
  const signInHref = '/auth/sign-in?returnTo=%2Fnew'

  it.each([
    ['the header', ShellHeader, {}],
    ['the layout', ShellLayout, { currentPath: '/new' }],
    ['the «Меню» screen', ShellMenuScreen, { currentPath: '/menu' }],
  ])('%s gives the link its address and passes the press on', (_, component, props) => {
    wrapper = mount(component as typeof ShellHeader, {
      props: { ...props, signInHref },
      global,
      attachTo: document.body,
    })
    const link = wrapper.get('[data-nav="login"]')
    expect(link.attributes('href')).toBe(signInHref)
    press(link.element)
    expect(wrapper.emitted('sign-in')).toHaveLength(1)
  })
})
