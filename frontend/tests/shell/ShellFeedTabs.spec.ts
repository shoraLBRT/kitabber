// Acceptance of E08-04b (#413): the tabs of the feeds under the phone's header — the three feeds of the left menu, the
// current one, where the strip is shown, a second tap. The real strip (under the header, scrolled sideways, hidden with
// the header) is checked in both profiles in e2e/feed-tabs.spec.ts.
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import ShellFeedTabs from '../../components/shell/ShellFeedTabs.vue'
import ShellLayout from '../../components/shell/ShellLayout.vue'
import { currentFeed, feedNav, mainNav } from '../../utils/navigation'
import { global } from './fixtures'

let wrapper: ReturnType<typeof mount> | undefined
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.restoreAllMocks()
})

const mountTabs = (currentPath: string) => {
  wrapper = mount(ShellFeedTabs, { props: { currentPath }, global, attachTo: document.body })
  return wrapper
}

function click(element: Element, init: MouseEventInit = {}) {
  const event = new MouseEvent('click', { bubbles: true, cancelable: true, ...init })
  element.dispatchEvent(event)
  return event
}

describe('ShellFeedTabs', () => {
  it('is a navigation landmark with links to the three feeds of the left menu, not an ARIA tablist', () => {
    const w = mountTabs('/new')
    expect(w.get('nav').attributes('aria-label')).toBe('Ленты')
    expect(w.findAll('a').map((a) => [a.text(), a.attributes('href')])).toEqual([
      ['Популярное', '/popular'],
      ['Свежее', '/new'],
      ['Моя лента', '/my'],
    ])
    expect(feedNav).toEqual(mainNav.slice(0, 3))
    expect(w.find('[role="tablist"], [role="tab"]').exists()).toBe(false)
  })

  it.each([
    ['/', 'popular'],
    ['/popular', 'popular'],
    ['/top/week', 'popular'],
    ['/new', 'new'],
    ['/new/', 'new'],
    ['/my', 'my'],
  ])('marks the feed of %s as the current one: %s', (path, id) => {
    const current = mountTabs(path).findAll('[aria-current="page"]')
    expect(current.map((a) => a.attributes('data-feed'))).toEqual([id])
  })

  it('scrolls to the top on a tap on the open feed and follows the other links', () => {
    const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => {})
    const w = mountTabs('/')
    expect(click(w.get('[data-feed="popular"]').element).defaultPrevented).toBe(true)
    expect(scrollTo).toHaveBeenCalledWith(expect.objectContaining({ top: 0 }))
    scrollTo.mockClear()
    click(w.get('[data-feed="popular"]').element, { ctrlKey: true })
    click(w.get('[data-feed="new"]').element)
    expect(scrollTo).not.toHaveBeenCalled()
  })

  it('leads from the top of a period to the feed by hotness', () => {
    const scrollTo = vi.spyOn(window, 'scrollTo').mockImplementation(() => {})
    click(mountTabs('/top/week').get('[data-feed="popular"]').element)
    expect(scrollTo).not.toHaveBeenCalled()
  })
})

describe('ShellLayout with the tabs of the feeds', () => {
  it.each(['/', '/popular', '/top/day', '/new', '/my'])('shows them in the header of %s', (currentPath) => {
    wrapper = mount(ShellLayout, { props: { currentPath }, global })
    expect(wrapper.find('[data-testid="shell-header"] [data-testid="feed-tabs"]').exists()).toBe(true)
  })

  it.each(['/rating', '/viewed', '/menu', '/topics', '/newsletter'])('has none on %s', (currentPath) => {
    expect(currentFeed(currentPath)).toBeUndefined()
    wrapper = mount(ShellLayout, { props: { currentPath }, global })
    expect(wrapper.find('[data-testid="feed-tabs"]').exists()).toBe(false)
  })
})
