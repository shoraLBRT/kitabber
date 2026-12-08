// Acceptance of E02-05 (#15): the desktop shell's landmarks, skip link, header, left menu with the active item and
// the right column. Real widths and stickiness are checked through the style contract in layout.spec.ts; the
// browser test at 1440 and 925–1240 px comes with the Playwright profiles (#17).
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it } from 'vitest'
import ShellLayout from '../../components/shell/ShellLayout.vue'
import { mainNav } from '../../utils/navigation'
import { global } from './fixtures'

let wrapper: ReturnType<typeof mount> | undefined
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

const mountShell = (props: Record<string, unknown> = {}, slots: Record<string, string> = {}) => {
  wrapper = mount(ShellLayout, {
    props: { currentPath: '/', ...props },
    slots: { default: '<h1>Экран</h1>', ...slots },
    global,
    attachTo: document.body,
  })
  return wrapper
}

describe('ShellLayout', () => {
  it('has the header, the main menu, the main content and the right column as landmarks', () => {
    const w = mountShell()
    expect(w.findAll('header')).toHaveLength(1)
    expect(w.get('[data-column="menu"] nav').attributes('aria-label')).toBe('Основное меню')
    const main = w.get('main')
    expect(main.attributes('id')).toBe('content')
    expect(main.attributes('tabindex')).toBe('-1')
    expect(main.text()).toContain('Экран')
    expect(w.get('aside').attributes('aria-label')).toBe('Боковая колонка')
  })

  // E15-05 (#164, ADR-0171): a general ban shows «Аккаунт ограничен до …: причина» and closes «Написать» with an
  // explanation; a messaging ban alone shows its line and leaves «Написать» open.
  it('shows a ban above the content and closes «Написать» only for a general one', () => {
    expect(mountShell().find('[data-testid="restriction-banner"]').exists()).toBe(false)
    wrapper!.unmount()

    const general = {
      kind: 'general',
      until: '2026-12-07T12:00:00Z',
      reason: 'spam',
      reasonTitle: 'Спам и обман',
      note: 'Рассылка',
    }
    const w = mountShell({ restrictions: [general] })
    const banner = w.get('main').get('[data-testid="restriction-banner"]')
    expect(banner.attributes('role')).toBe('status')
    expect(banner.text()).toMatch(/^Аккаунт ограничен до 7 декабря 2026.*: Спам и обман\. Рассылка/)
    expect(banner.text()).toContain('Можно читать')
    const write = w.get('header [data-nav="write"]')
    expect(write.element.tagName).toBe('BUTTON')
    expect(write.attributes('disabled')).toBeDefined()
    expect(write.attributes('title')).toContain('Аккаунт ограничен')
    expect(w.get('[data-testid="write-button"]').attributes('disabled')).toBeDefined()
    wrapper!.unmount()

    const messages = mountShell({
      restrictions: [
        { kind: 'messages', until: null, reason: 'abuse', reasonTitle: 'Оскорбления и травля', note: null },
      ],
    })
    expect(messages.get('[data-testid="restriction-banner"]').text()).toBe(
      'Сообщения закрыты навсегда: Оскорбления и травля',
    )
    expect(messages.get('header [data-nav="write"]').element.tagName).toBe('A')
  })

  // «Нет интернета» (E02-07, ADR-0057): the bar above the content, the shell itself stays as it is.
  it('shows «Нет подключения» above the content only while offline', () => {
    expect(mountShell().find('[data-testid="offline-banner"]').exists()).toBe(false)
    wrapper!.unmount()

    const main = mountShell({ offline: true }).get('main')
    const banner = main.get('[data-testid="offline-banner"]')
    expect(banner.attributes('role')).toBe('status')
    expect(banner.text()).toContain('Нет подключения')
    expect(main.element.firstElementChild).toBe(banner.element)
    expect(main.text()).toContain('Экран')
  })

  it('places the columns in the order menu, feed, right column', () => {
    const columns = mountShell()
      .findAll('[data-column]')
      .map((c) => c.attributes('data-column'))
    expect(columns).toEqual(['menu', 'feed', 'aside'])
  })

  it('starts with a skip link to the main content', () => {
    const w = mountShell()
    const first = w.element.querySelector('a, button, input')!
    expect(first.textContent).toBe('Перейти к содержимому')
    expect(first.getAttribute('href')).toBe('#content')
    expect(document.getElementById('content')).toBe(w.get('main').element)
  })

  it('keeps the keyboard order of the visual order: header, menu, content, floating button, bottom bar', () => {
    const w = mountShell({}, { default: '<button>В ленте</button>' })
    const order = [...w.element.querySelectorAll('a, button, input')].map((el) =>
      el.closest('header') ? 'header' : el.closest('nav') ? 'nav' : el.closest('main') ? 'main' : 'other',
    )
    const collapsed = order.filter((v, i) => v !== order[i - 1])
    expect(collapsed).toEqual(['other', 'header', 'nav', 'main', 'other', 'nav'])
  })

  it('shows the menu items of the spec, without collections or monetization', () => {
    const nav = mountShell().get('[data-testid="shell-nav"]')
    const text = nav.text()
    for (const label of ['Популярное', 'Свежее', 'Моя лента', 'Сообщения', 'Рейтинг', 'Темы', 'Показать все'])
      expect(text).toContain(label)
    for (const label of ['О проекте', 'Правила', 'Тема оформления']) expect(text).toContain(label)
    expect(text).not.toMatch(/Коллекц|Донат|Подписк|Реклам/)
  })

  it.each([
    ['/', 'popular'],
    ['/popular', 'popular'],
    ['/new', 'new'],
    ['/new/', 'new'],
    ['/my', 'my'],
    ['/messages/42', 'messages'],
    ['/rating', 'rating'],
    ['/rules', 'rules'],
  ])('marks the current screen at %s', (path, id) => {
    const w = mountShell({ currentPath: path })
    const current = w.findAll('[data-testid="shell-nav"] [aria-current="page"]')
    expect(current).toHaveLength(1)
    expect(current[0]!.attributes('data-nav')).toBe(id)
  })

  it('marks nothing on a screen outside the menu', () => {
    expect(mountShell({ currentPath: '/u/anna' }).findAll('[aria-current]')).toHaveLength(0)
  })

  it('lists the reader topics when there are any', () => {
    const w = mountShell({ topics: [{ id: 'books', label: 'Книги', to: '/books' }], currentPath: '/books' })
    const current = w.get('[data-testid="shell-nav"] [aria-current="page"]')
    expect(current.text()).toBe('Книги')
  })

  it('links every main menu item to its own address', () => {
    const hrefs = mountShell()
      .findAll('[data-testid="shell-nav"] [data-nav]')
      .map((a) => a.attributes('href'))
    for (const item of mainNav) expect(hrefs).toContain(item.to)
    expect(new Set(hrefs).size).toBe(hrefs.length)
  })

  it('shows the default right column widgets, and lets a page replace them', () => {
    const w = mountShell()
    const titles = w.findAll('aside h2').map((h) => h.text())
    expect(titles).toEqual(['Популярные комментарии', 'Интересные блоги'])
    wrapper!.unmount()
    const custom = mountShell({}, { aside: '<p>Свой виджет</p>' })
    expect(custom.get('[data-column="aside"]').text()).toBe('Свой виджет')
  })

  it('lets a page replace the phone shell in the mobile slot', () => {
    const w = mountShell({}, { mobile: '<p data-testid="own-bar">Своя панель</p>' })
    expect(w.find('[data-testid="own-bar"]').exists()).toBe(true)
    expect(w.find('[data-testid="tab-bar"]').exists()).toBe(false)
  })

  it('gives a full-screen page the phone without the bottom bar and the floating button, keeping the columns', () => {
    const w = mountShell({ fullscreen: true })
    expect(w.get('[data-testid="shell"]').classes()).toContain('shell--fullscreen')
    expect(w.find('[data-testid="tab-bar"]').exists()).toBe(false)
    expect(w.find('[data-testid="write-button"]').exists()).toBe(false)
    expect(w.find('[data-column="menu"]').exists()).toBe(true)
    expect(w.find('[data-column="aside"]').exists()).toBe(true)
    expect(w.find('[data-testid="shell-header"]').exists()).toBe(true)
  })

  it('passes header events up', async () => {
    const w = mountShell({ user: { name: 'Анна' } })
    await w.get('button[aria-label="Поиск"]').trigger('click')
    expect(w.emitted('search')).toHaveLength(1)
    await w.get('button[aria-haspopup="menu"]').trigger('click')
    await flushPromises()
    await w.get('[role="menuitem"][data-id="settings"]').trigger('click')
    expect(w.emitted('account')).toEqual([['settings']])
  })
})
