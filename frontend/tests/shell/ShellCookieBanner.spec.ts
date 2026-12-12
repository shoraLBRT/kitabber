// E02-13 (#66, ADR-0066): the cookie banner asks until a choice, and «Разрешить все» and «Только необходимые» record
// it.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { createSSRApp } from 'vue'
import { renderToString } from 'vue/server-renderer'
import ShellCookieBanner from '../../components/shell/ShellCookieBanner.vue'
import { resetCookieConsentForTests } from '../../composables/useCookieConsent'
import { readCookie } from '../../utils/cookie-consent'
import { global } from './fixtures'

let wrapper: ReturnType<typeof mount> | undefined
function clearConsent() {
  document.cookie = 'cookie_consent=; path=/; max-age=0'
}
beforeEach(() => {
  resetCookieConsentForTests()
  clearConsent()
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  clearConsent()
})

async function mountBanner() {
  wrapper = mount(ShellCookieBanner, { global })
  await flushPromises()
  return wrapper
}

function renderServer() {
  const app = createSSRApp(ShellCookieBanner)
  app.component('NuxtLink', global.components.NuxtLink)
  return renderToString(app)
}

describe('ShellCookieBanner', () => {
  it('is a named region with two equal choices and a link to the settings', async () => {
    const banner = await mountBanner()
    const region = banner.get('section')
    expect(region.attributes('aria-label')).toBe('Согласие на cookie')
    const buttons = banner.findAll('button')
    expect(buttons.map((button) => button.text())).toEqual(['Только необходимые', 'Разрешить все'])
    expect(new Set(buttons.map((button) => button.classes().join(' '))).size).toBe(1)
    expect(banner.get('a').attributes('href')).toBe('/settings/cookies')
    expect(banner.get('a').text()).toBe('Настроить')
  })

  it('is followed by a hidden space, so the end of a phone page can be scrolled out from under it (E11-02)', async () => {
    const banner = await mountBanner()
    const space = banner.get('.cookie-banner__space')
    expect(space.attributes('aria-hidden')).toBe('true')
    await banner.get('button').trigger('click')
    expect(banner.find('.cookie-banner__space').exists()).toBe(false)
  })

  it.each([
    ['Только необходимые', 'v1.analytics-0'],
    ['Разрешить все', 'v1.analytics-1'],
  ])('«%s» records the choice and hides the banner', async (label, value) => {
    const banner = await mountBanner()
    await banner
      .findAll('button')
      .find((button) => button.text() === label)!
      .trigger('click')
    expect(readCookie(document.cookie, 'cookie_consent')).toBe(value)
    expect(banner.find('section').exists()).toBe(false)
  })

  it('does not show once a choice is saved', async () => {
    document.cookie = 'cookie_consent=v1.analytics-0; path=/'
    const banner = await mountBanner()
    expect(banner.find('section').exists()).toBe(false)
  })

  // E17-04 (ADR-0261): the server renders the banner from the cookie the page came with, so it is in the first paint
  // and not a late block that becomes the LCP; renderToString runs no onMounted, as on the server.
  it('is in the server page without a saved choice and not with one', async () => {
    const without = await renderServer()
    expect(without).toContain('data-testid="cookie-banner"')
    document.cookie = 'cookie_consent=v1.analytics-1; path=/'
    const withChoice = await renderServer()
    expect(withChoice).not.toContain('data-testid="cookie-banner"')
  })
})
