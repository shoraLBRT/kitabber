// Acceptance of E04-08 (#69): «Основные» keeps the colour theme in the account — read when the site starts, so the
// choice made on another device holds here, and saved at once; the section shows a skeleton while loading, an error
// with «Повторить», and a failed save puts the previous choice back with a toast. The left menu's switch saves to the
// same place.
// E02-09 (#212, ADR-0230): the reading font and the text size beside it, by the names of the tokens, put on <html>.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { GeneralChange, Preferences, PreferencesApi } from '../../api/preferences'
import GeneralSettingsForm from '../../components/settings/GeneralSettingsForm.vue'
import ShellThemeSwitch from '../../components/shell/ShellThemeSwitch.vue'
import {
  connectAccountPreferences,
  resetAccountPreferencesForTests,
} from '../../composables/useAccountPreferences'
import { applyReading, resetReadingForTests, type Reading } from '../../composables/useReading'
import { resetThemeForTests, themeStorageKey, type ThemeChoice } from '../../composables/useTheme'
import { useToast } from '../../composables/useToast'

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => {
  resetThemeForTests()
  resetReadingForTests()
  resetAccountPreferencesForTests()
  useToast().clear()
  window.localStorage.clear()
  delete document.documentElement.dataset.theme
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

/** The account on the server: what it holds and what was saved to it. */
function fakeAccount(
  theme: ThemeChoice,
  options: { load?: boolean; save?: boolean; reading?: Partial<Reading> } = {},
) {
  const saved: GeneralChange[] = []
  const api: PreferencesApi = {
    load: vi.fn(async (): Promise<Preferences | null> =>
      options.load === false
        ? null
        : {
            general: { theme, readingFont: 'sans', readingSize: 'medium', ...options.reading },
            feeds: {
              freshMinRating: null,
              homeFeed: 'popular',
              autoplayVideo: true,
              hideViewed: false,
              myFeedSort: 'date',
            },
            messages: { incoming: 'everyone' },
          },
    ),
    saveFeeds: vi.fn(async () => true),
    saveGeneral: vi.fn(async (value: GeneralChange) => {
      if (options.save === false) return false
      saved.push(value)
      return true
    }),
  }
  return { api, saved }
}

const radios = () => wrapper!.findAll<HTMLInputElement>('input[type="radio"]')
const group = (name: string) => wrapper!.get(`[data-testid="${name}-settings"]`)
const radio = (name: string, value: string) => group(name).get<HTMLInputElement>(`input[value="${value}"]`)
const checked = (name = 'theme') => group(name).get<HTMLInputElement>('input:checked').element.value
const html = document.documentElement
const messages = () => useToast().toasts.map((toast) => toast.message)

describe('GeneralSettingsForm', () => {
  it('shows a skeleton until the account is read', async () => {
    wrapper = mount(GeneralSettingsForm)
    expect(wrapper.find('[data-testid="settings-loading"]').attributes('aria-busy')).toBe('true')
    expect(radios()).toHaveLength(0)
  })

  it('applies the theme chosen on another device over this browser’s', async () => {
    window.localStorage.setItem(themeStorageKey, 'light')
    const { api } = fakeAccount('dark')
    await connectAccountPreferences(api)
    wrapper = mount(GeneralSettingsForm)
    await flushPromises()

    expect(document.documentElement.dataset.theme).toBe('dark')
    expect(window.localStorage.getItem(themeStorageKey)).toBe('dark')
    expect(group('theme').get('legend').text()).toBe('Тема оформления')
    expect(
      group('theme')
        .findAll<HTMLInputElement>('input')
        .map((input) => input.element.value),
    ).toEqual(['system', 'light', 'dark'])
    expect(
      group('theme')
        .findAll('label')
        .map((label) => label.text()),
    ).toEqual(['Как в системе', 'Светлая', 'Тёмная'])
    expect(checked()).toBe('dark')
  })

  it('saves a new choice to the account at once and says so', async () => {
    const { api, saved } = fakeAccount('system')
    await connectAccountPreferences(api)
    wrapper = mount(GeneralSettingsForm)
    await flushPromises()

    await radios()[2]!.setValue(true)
    await flushPromises()

    expect(document.documentElement.dataset.theme).toBe('dark')
    expect(saved).toEqual([{ theme: 'dark' }])
    expect(messages()).toEqual(['Изменения сохранены'])
  })

  it('puts the previous choice back when the save fails', async () => {
    const { api } = fakeAccount('light', { save: false })
    await connectAccountPreferences(api)
    wrapper = mount(GeneralSettingsForm)
    await flushPromises()

    await radios()[2]!.setValue(true)
    await flushPromises()

    expect(document.documentElement.dataset.theme).toBe('light')
    expect(checked()).toBe('light')
    expect(messages()).toEqual(['Не удалось сохранить. Попробуйте ещё раз.'])
  })

  it('offers «Повторить» when the account could not be read', async () => {
    const { api } = fakeAccount('dark', { load: false })
    await connectAccountPreferences(api)
    wrapper = mount(GeneralSettingsForm)
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toBe('Проверьте соединение и попробуйте ещё раз.')
    vi.mocked(api.load).mockResolvedValueOnce({
      general: { theme: 'dark', readingFont: 'sans', readingSize: 'medium' },
      feeds: {
        freshMinRating: null,
        homeFeed: 'popular',
        autoplayVideo: true,
        hideViewed: false,
        myFeedSort: 'date',
      },
      messages: { incoming: 'everyone' },
    })
    await wrapper.get('button').trigger('click')
    await flushPromises()

    expect(checked()).toBe('dark')
    expect(document.documentElement.dataset.theme).toBe('dark')
  })
})

describe('the reading font and size', () => {
  async function open(options: Parameters<typeof fakeAccount>[1] = {}) {
    const account = fakeAccount('system', options)
    await connectAccountPreferences(account.api)
    wrapper = mount(GeneralSettingsForm)
    await flushPromises()
    return account
  }

  it('shows the defaults with no attribute on the page, and a sample of the text', async () => {
    await open()
    expect(group('reading-font').get('legend').text()).toBe('Шрифт чтения')
    expect(group('reading-size').get('legend').text()).toBe('Размер текста')
    expect(
      group('reading-size')
        .findAll('label')
        .map((label) => label.text()),
    ).toEqual(['Мелкий', 'Обычный', 'Крупный', 'Очень крупный'])
    expect([checked('reading-font'), checked('reading-size')]).toEqual(['sans', 'medium'])
    expect(html.hasAttribute('data-reading-font') || html.hasAttribute('data-reading-size')).toBe(false)
    expect(wrapper!.get('[data-testid="reading-sample"]').text()).toContain('Так будет выглядеть текст поста')
  })

  it('applies the choice made on another device', async () => {
    await open({ reading: { readingFont: 'serif', readingSize: 'xlarge' } })
    expect([checked('reading-font'), checked('reading-size')]).toEqual(['serif', 'xlarge'])
    expect(html.getAttribute('data-reading-font')).toBe('serif')
    expect(html.getAttribute('data-reading-size')).toBe('xlarge')
  })

  it('takes a value that is not a token for the default', async () => {
    applyReading({ readingFont: 'serif', readingSize: 'large' })
    await open({ reading: { readingFont: 'comic', readingSize: '40px' } as unknown as Reading })
    expect([checked('reading-font'), checked('reading-size')]).toEqual(['sans', 'medium'])
    expect(html.hasAttribute('data-reading-font') || html.hasAttribute('data-reading-size')).toBe(false)
  })

  it('saves only what changed, applies it at once and says so', async () => {
    const { saved } = await open()
    await radio('reading-font', 'serif').setValue(true)
    expect(html.getAttribute('data-reading-font')).toBe('serif')
    await flushPromises()
    await radio('reading-size', 'small').setValue(true)
    await flushPromises()
    expect(html.getAttribute('data-reading-size')).toBe('small')
    expect(saved).toEqual([{ readingFont: 'serif' }, { readingSize: 'small' }])
    expect(messages()).toContain('Изменения сохранены')
  })

  it('puts the previous choice back when the save fails', async () => {
    await open({ save: false, reading: { readingSize: 'large' } })
    await radio('reading-size', 'xlarge').setValue(true)
    await radio('reading-font', 'serif').setValue(true)
    await flushPromises()
    expect([checked('reading-font'), checked('reading-size')]).toEqual(['sans', 'large'])
    expect(html.getAttribute('data-reading-size')).toBe('large')
    expect(html.hasAttribute('data-reading-font')).toBe(false)
    expect(messages()).toContain('Не удалось сохранить. Попробуйте ещё раз.')
  })
})

describe('the left menu’s theme switch', () => {
  it('saves to the account while signed in', async () => {
    const { api, saved } = fakeAccount('system')
    await connectAccountPreferences(api)
    wrapper = mount(ShellThemeSwitch)
    await flushPromises()

    await radios()[1]!.setValue(true)
    await flushPromises()

    expect(saved).toEqual([{ theme: 'light' }])
    expect(document.documentElement.dataset.theme).toBe('light')
  })

  it('keeps the choice in this browser only for a guest', async () => {
    wrapper = mount(ShellThemeSwitch)
    await flushPromises()

    await radios()[2]!.setValue(true)
    await flushPromises()

    expect(window.localStorage.getItem(themeStorageKey)).toBe('dark')
    expect(messages()).toEqual([])
  })
})
