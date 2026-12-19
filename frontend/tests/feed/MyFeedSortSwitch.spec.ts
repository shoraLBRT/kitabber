import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import MyFeedSortSwitch from '../../components/feed/MyFeedSortSwitch.vue'
import { accountMyFeedSort, type Preferences } from '../../api/preferences'

// The order of «Моя лента» (E08-04a, ADR-0089); the page against the fake API is in e2e/my-feed.spec.ts and the order
// itself is the server's (MyFeedApiTests).
describe('MyFeedSortSwitch', () => {
  it('offers both orders and presses the one in use', () => {
    const wrapper = mount(MyFeedSortSwitch, { props: { current: 'popular' } })
    expect(wrapper.get('[role="group"]').attributes('aria-label')).toBe('Сортировка')
    expect(wrapper.findAll('button').map((option) => option.text())).toEqual(['По дате', 'По популярности'])
    expect(wrapper.findAll('[aria-pressed="true"]').map((option) => option.text())).toEqual([
      'По популярности',
    ])
  })

  it('asks for the other order, and not for the one in use', async () => {
    const wrapper = mount(MyFeedSortSwitch, { props: { current: 'date' } })
    await wrapper.get('[data-sort="date"]').trigger('click')
    await wrapper.get('[data-sort="popular"]').trigger('click')
    expect(wrapper.emitted('choose')).toEqual([['popular']])
  })
})

describe('accountMyFeedSort', () => {
  const of = (myFeedSort: string) => ({ feeds: { myFeedSort } }) as unknown as Preferences

  it('is the saved order, and by date when it is unknown or was not read', () => {
    expect(accountMyFeedSort(of('popular'))).toBe('popular')
    expect(accountMyFeedSort(of('date'))).toBe('date')
    expect(accountMyFeedSort(of('rating'))).toBe('date')
    expect(accountMyFeedSort(null)).toBe('date')
  })
})
