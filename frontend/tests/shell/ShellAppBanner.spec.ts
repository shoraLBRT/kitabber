// #591 (ADR-0229): the banner «В приложение» — who sees it, the browser's dialog on Android, the words on iOS, and how
// long a closed one stays away. The place on the screen is checked by e2e/app-banner.spec.ts.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import brand from '../../../brand/brand.json'
import ShellAppBanner from '../../components/shell/ShellAppBanner.vue'
import { appBannerQuery, installedQuery, resetAppBannerForTests } from '../../composables/useAppBanner'
import { resetCookieConsentForTests } from '../../composables/useCookieConsent'
import {
  appBannerClosed,
  appBannerDays,
  appBannerKey,
  canAddToHomeScreen,
  installPromptScript,
  rememberAppBannerClosed,
  touchQuery,
  type InstallPromptWindow,
} from '../../utils/app-banner'
import { global } from './fixtures'

const safari =
  'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1'
const chromeIos = safari.replace('Version/18.0', 'CriOS/130.0.0.0')
const mac =
  'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15'
const android =
  'Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Mobile Safari/537.36'

let matching: Set<string>
let wrapper: ReturnType<typeof mount> | undefined
// What the script in the head listens with, so that a test can take it away again.
let headListeners: [string, EventListener][] = []

function device(userAgent: string, standalone?: boolean) {
  vi.stubGlobal('navigator', { userAgent, maxTouchPoints: 5, standalone })
}

function runHeadScript() {
  const add = (type: string, listener: EventListener) => {
    headListeners.push([type, listener])
    window.addEventListener(type, listener)
  }
  new Function('addEventListener', installPromptScript)(add)
}

function offer(outcome: 'accepted' | 'dismissed' = 'accepted') {
  const prompt = vi.fn(() => Promise.resolve())
  const event = Object.assign(new Event('beforeinstallprompt', { cancelable: true }), {
    prompt,
    userChoice: Promise.resolve({ outcome }),
  })
  window.dispatchEvent(event)
  return { prompt, event }
}

async function open() {
  wrapper = mount(ShellAppBanner, { global, attachTo: document.body })
  await flushPromises()
  return wrapper
}
const shown = () => wrapper!.find('section').exists()

beforeEach(() => {
  resetAppBannerForTests()
  resetCookieConsentForTests()
  localStorage.clear()
  document.cookie = 'cookie_consent=v1.analytics-0; path=/'
  matching = new Set([appBannerQuery, touchQuery])
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: matching.has(query),
    addEventListener: () => {},
    removeEventListener: () => {},
  }))
  device(android)
  runHeadScript()
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  for (const [type, listener] of headListeners) window.removeEventListener(type, listener)
  headListeners = []
  document.cookie = 'cookie_consent=; path=/; max-age=0'
  vi.unstubAllGlobals()
})

describe('where the browser can install', () => {
  it('has no banner, and so no dead button, until the browser offers', async () => {
    await open()
    expect(shown()).toBe(false)
    const { event } = offer()
    await flushPromises()
    expect(event.defaultPrevented).toBe(true)
    expect(wrapper!.get('section').attributes('aria-label')).toBe('В приложение')
    expect(wrapper!.text()).toContain(brand.name)
  })

  it('takes an offer made before the app started, and opens the dialog once', async () => {
    const { prompt } = offer()
    await open()
    const button = wrapper!.get('.app-banner__install')
    await button.trigger('click')
    await button.trigger('click')
    await flushPromises()
    expect(prompt).toHaveBeenCalledTimes(1)
    expect(shown()).toBe(false)
    // Installed, not refused: nothing is remembered.
    expect(localStorage.getItem(appBannerKey)).toBeNull()
  })

  it('a refusal in the dialog closes the banner for as long as the cross does', async () => {
    offer('dismissed')
    await open()
    await wrapper!.get('.app-banner__install').trigger('click')
    await flushPromises()
    expect(shown()).toBe(false)
    expect(appBannerClosed(localStorage)).toBe(true)
    offer()
    await flushPromises()
    expect(shown()).toBe(false)
  })

  it('goes when the site is installed from the menu of the browser', async () => {
    offer()
    await open()
    expect(shown()).toBe(true)
    window.dispatchEvent(new Event('appinstalled'))
    await flushPromises()
    expect(shown()).toBe(false)
  })

  it('goes when the browser takes the offer back', async () => {
    offer().prompt.mockRejectedValueOnce(new Error('gone'))
    await open()
    await wrapper!.get('.app-banner__install').trigger('click')
    await flushPromises()
    expect(shown()).toBe(false)
  })

  it('leaves a computer its own way of installing', () => {
    matching.clear()
    expect(offer().event.defaultPrevented).toBe(false)
    expect((window as InstallPromptWindow).installPrompt).toBeUndefined()
  })
})

describe('on iOS', () => {
  beforeEach(() => device(safari))

  it('says how to add the site, without a button for it', async () => {
    await open()
    expect(wrapper!.text()).toContain('«Поделиться»')
    expect(wrapper!.text()).toContain('«На экран „Домой“»')
    expect(wrapper!.findAll('button').map((b) => b.attributes('aria-label'))).toEqual([
      'Закрыть предложение установить приложение',
    ])
  })

  it.each([
    ['Safari', safari, 5, true],
    ['Chrome', chromeIos, 5, true],
    ['an iPad, which calls itself a Mac', mac, 5, true],
    ['a Mac', mac, 0, false],
    ['a browser inside an app', safari.replace(/ Version.*/, ' Mobile/15E148'), 5, false],
    ['Instagram', `${safari} Instagram 350.0`, 5, false],
    ['Android', android, 5, false],
  ])('%s can add it: case %#', (_, userAgent, touch, can) => {
    expect(canAddToHomeScreen(userAgent, touch)).toBe(can)
  })

  it('is not in the opened app of iOS', async () => {
    device(safari, true)
    await open()
    expect(shown()).toBe(false)
  })

  it('is not in an installed app, nor on a wide screen', async () => {
    matching.add(installedQuery)
    await open()
    expect(shown()).toBe(false)
    wrapper!.unmount()
    matching.clear()
    await open()
    expect(shown()).toBe(false)
  })

  it('waits for the answer about cookies', async () => {
    document.cookie = 'cookie_consent=; path=/; max-age=0'
    await open()
    expect(shown()).toBe(false)
  })

  it('closed, gives the focus to the content, is remembered and frees its room', async () => {
    const content = document.createElement('main')
    content.id = 'content'
    content.tabIndex = -1
    document.body.append(content)
    await open()
    const cross = wrapper!.get('.app-banner__close')
    ;(cross.element as HTMLElement).focus()
    await cross.trigger('click')
    expect(shown()).toBe(false)
    expect(wrapper!.find('.app-banner__space').exists()).toBe(false)
    expect(document.activeElement).toBe(content)
    content.remove()
    // The next page load.
    wrapper!.unmount()
    resetAppBannerForTests()
    await open()
    expect(shown()).toBe(false)
  })
})

describe('a closed banner', () => {
  const day = 24 * 60 * 60 * 1000
  const now = Date.UTC(2026, 11, 8)

  it(`stays away for ${appBannerDays} days`, () => {
    expect(appBannerClosed(localStorage, now)).toBe(false)
    rememberAppBannerClosed(localStorage, now)
    expect(appBannerClosed(localStorage, now + appBannerDays * day - 1)).toBe(true)
    expect(appBannerClosed(localStorage, now + appBannerDays * day)).toBe(false)
    // Closed while the clock ran years ahead.
    expect(appBannerClosed(localStorage, now - 1000 * day)).toBe(false)
  })

  it('an unreadable note or a blocked storage does not break the page', () => {
    localStorage.setItem(appBannerKey, 'yesterday')
    expect(appBannerClosed(localStorage, now)).toBe(false)
    const blocked = {
      getItem: () => {
        throw new Error('blocked')
      },
      setItem: () => {
        throw new Error('blocked')
      },
    } as unknown as Storage
    expect(appBannerClosed(blocked, now)).toBe(false)
    expect(() => rememberAppBannerClosed(blocked, now)).not.toThrow()
    expect(appBannerClosed(undefined, now)).toBe(false)
  })
})
