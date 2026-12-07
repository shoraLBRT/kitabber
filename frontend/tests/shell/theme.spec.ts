// E02-08 (#199, ADR-0210): the theme before the first paint — the inline script of the head applies the browser's
// choice, the account's comes with the page — and a choice made in another tab holds here.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import ShellThemeSwitch from '../../components/shell/ShellThemeSwitch.vue'
import {
  followOtherTabs,
  resetThemeForTests,
  startWithTheme,
  themeKey,
  themeStorageKey,
  useTheme,
} from '../../composables/useTheme'
import { themeScript } from '../../utils/theme-script'

const html = document.documentElement
// As the browser runs the inline script: classic, in the global scope.
const runScript = () => new Function(themeScript)()

let wrapper: ReturnType<typeof mount> | undefined
beforeEach(() => {
  resetThemeForTests()
  window.localStorage.clear()
  delete html.dataset.theme
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

const checked = () =>
  wrapper!.findAll<HTMLInputElement>('input[type="radio"]').find((radio) => radio.element.checked)?.element
    .value

describe('the script of the head', () => {
  it.each(['light', 'dark'])('applies the remembered %s theme', (theme) => {
    window.localStorage.setItem(themeStorageKey, theme)
    runScript()
    expect(html.dataset.theme).toBe(theme)
  })

  it.each([null, 'system', 'purple'])('leaves the theme to the system with %s remembered', (saved) => {
    if (saved) window.localStorage.setItem(themeStorageKey, saved)
    runScript()
    expect(html.dataset.theme).toBeUndefined()
  })

  it('leaves the theme to the system when the storage is blocked', () => {
    vi.stubGlobal('localStorage', {
      getItem() {
        throw new DOMException('blocked', 'SecurityError')
      },
    })
    expect(runScript).not.toThrow()
    expect(html.dataset.theme).toBeUndefined()
  })
})

describe('the page rendered with the account’s theme', () => {
  it('shows it in the switch from the first render, whatever the browser remembers', async () => {
    window.localStorage.setItem(themeStorageKey, 'light')
    html.dataset.theme = 'dark'
    startWithTheme('dark')
    wrapper = mount(ShellThemeSwitch)
    expect(checked()).toBe('dark')
    await flushPromises()
    expect(checked()).toBe('dark')
    expect(html.dataset.theme).toBe('dark')
  })

  it('takes the theme of its own request on the server', () => {
    wrapper = mount(ShellThemeSwitch, { global: { provide: { [themeKey as symbol]: ref('dark') } } })
    expect(checked()).toBe('dark')
    // The next request of the same process starts from the default.
    expect(useTheme().theme.value).toBe('system')
  })
})

describe('another tab', () => {
  const changed = (key: string | null) => window.dispatchEvent(new StorageEvent('storage', { key }))

  it('passes its choice on, back to the system too', async () => {
    const stop = followOtherTabs()
    wrapper = mount(ShellThemeSwitch)
    window.localStorage.setItem(themeStorageKey, 'dark')
    changed('something-else')
    expect(html.dataset.theme).toBeUndefined()
    changed(themeStorageKey)
    await flushPromises()
    expect(html.dataset.theme).toBe('dark')
    expect(checked()).toBe('dark')

    window.localStorage.clear()
    changed(null)
    await flushPromises()
    expect(html.dataset.theme).toBeUndefined()
    expect(checked()).toBe('system')
    stop()
  })
})
