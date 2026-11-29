// E11-05 (#122, ADR-0130): the section «Подписки» — the rows, the search and the kinds, choosing rows one by one and
// all at once, «Отписаться (N)», the states (loading, error with «Повторить», empty, nothing found, «Показать ещё»), and
// the query and the helpers of the API. Against the fake API in both profiles: e2e/own-subscriptions.spec.ts.
import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import OwnSubscriptionList, {
  type OwnSubscriptionListState,
} from '../../components/subscriptions/OwnSubscriptionList.vue'
import {
  ownSubscriptionQuery,
  unsubscribeMany,
  withoutCards,
  loadOwnSubscriptions,
} from '../../api/own-subscriptions'
import type { ApiClient } from '../../api/client'
import type { SubscriptionCard } from '../../api/subscriptions'
import { accountNav } from '../../utils/navigation'

const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const boris: SubscriptionCard = {
  id: '0195f3a0-0000-7000-8000-0000000000b2',
  type: 'personal',
  name: 'Борис',
  nickname: 'boris',
  avatarSources: [],
  subscribed: true,
  own: false,
}
const books: SubscriptionCard = {
  ...boris,
  id: '0195f3a0-0000-7000-8000-0000000000b4',
  type: 'topic',
  name: 'Книги',
  nickname: 'books',
}

function mountList(state: OwnSubscriptionListState, props: Record<string, unknown> = {}) {
  return mount(OwnSubscriptionList, { props: { state, ...props }, global: { stubs } })
}

const found = (cards: SubscriptionCard[], hasMore = false): OwnSubscriptionListState => ({
  status: 'found',
  cards,
  hasMore,
})

describe('OwnSubscriptionList', () => {
  it('lists the person’s blogs and topics leading to their pages, nothing chosen yet', () => {
    const w = mountList(found([books, boris]))
    const rows = w.findAll('[data-testid="own-subscription"]')
    expect(rows.map((row) => row.get('a').attributes('href'))).toEqual(['/books', '/u/boris'])
    expect(rows.map((row) => row.get('[data-testid="own-subscription-name"]').text())).toEqual([
      'Книги',
      'Борис',
    ])
    expect(rows[0]!.text()).toContain('Тема')
    expect(rows[0]!.get('input').attributes('aria-label')).toBe('Выбрать: Книги')
    const button = w.get('[data-testid="own-subscriptions-unsubscribe"]')
    expect(button.text()).toBe('Отписаться')
    expect(button.attributes('disabled')).toBeDefined()
  })

  it('chooses rows one by one and all at once, and the button counts them', async () => {
    const w = mountList(found([books, boris]), {
      selected: [],
      'onUpdate:selected': (value: string[]) => w.setProps({ selected: value }),
    })
    await w.findAll('[data-testid="own-subscription-select"]')[1]!.setValue(true)
    expect(w.props('selected')).toEqual([boris.id])
    expect(w.get('[data-testid="own-subscriptions-unsubscribe"]').text()).toBe('Отписаться (1)')

    await w.get('[data-testid="own-subscriptions-select-all"]').setValue(true)
    expect(w.props('selected')).toEqual([books.id, boris.id])
    expect((w.get('[data-testid="own-subscriptions-select-all"]').element as HTMLInputElement).checked).toBe(
      true,
    )

    await w.get('[data-testid="own-subscriptions-unsubscribe"]').trigger('click')
    expect(w.emitted('unsubscribe')).toHaveLength(1)

    await w.get('[data-testid="own-subscriptions-select-all"]').setValue(false)
    expect(w.props('selected')).toEqual([])
  })

  it('holds the boxes while the unsubscribe is under way', () => {
    const w = mountList(found([books]), { selected: [books.id], unsubscribing: true })
    expect(w.get('[data-testid="own-subscription-select"]').attributes('disabled')).toBeDefined()
    expect(w.get('[data-testid="own-subscriptions-select-all"]').attributes('disabled')).toBeDefined()
  })

  it('passes the search and the kind up', async () => {
    const w = mountList(found([books]))
    await w.get('[data-testid="own-subscriptions-search"]').setValue('кни')
    await w.get('[data-testid="own-subscriptions-kind-topic"]').trigger('click')
    expect(w.emitted('update:search')).toEqual([['кни']])
    expect(w.emitted('update:kind')).toEqual([['topic']])
    expect(w.get('[data-testid="own-subscriptions-kind-topic"]').attributes('aria-pressed')).toBe('true')
  })

  it('shows skeletons, the error with «Повторить» and «Показать ещё»', async () => {
    expect(mountList({ status: 'loading' }).find('[data-testid="own-subscriptions-loading"]').exists()).toBe(
      true,
    )

    const failed = mountList({ status: 'error' })
    expect(failed.text()).toContain('Не удалось загрузить подписки.')
    await failed.get('[data-testid="own-subscriptions-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)

    const more = mountList(found([books], true), { moreFailed: true })
    expect(more.text()).toContain('Не удалось загрузить следующие подписки.')
    await more.get('[data-testid="own-subscriptions-more"]').trigger('click')
    expect(more.emitted('more')).toHaveLength(1)
  })

  it('says why the list is empty: no subscriptions of the kind, or none for the search', () => {
    const empty = (props: Record<string, unknown>) =>
      mountList(found([]), props).get('[data-testid="own-subscriptions-empty"]').text()
    expect(empty({})).toBe('Вы пока ни на кого не подписаны.')
    expect(empty({ kind: 'personal' })).toBe('Вы не подписаны ни на один блог.')
    expect(empty({ kind: 'topic' })).toBe('Вы не подписаны ни на одну тему.')
    expect(empty({ searched: ' кот ' })).toBe('По запросу «кот» подписок нет.')
  })
})

describe('the API of the section «Подписки»', () => {
  it('leaves empty values out of the query', () => {
    expect(ownSubscriptionQuery('  ', 'all')).toEqual({})
    expect(ownSubscriptionQuery(' кни ', 'topic', 'c1')).toEqual({ q: 'кни', type: 'topic', cursor: 'c1' })
  })

  it('reads a page and unsubscribes, telling a signed-out person from a failure', async () => {
    const page = { items: [books], nextCursor: null }
    const client = {
      GET: vi.fn().mockResolvedValue({ data: page }),
      POST: vi
        .fn()
        .mockResolvedValueOnce({ data: { unsubscribed: 2 }, response: { status: 200 } })
        .mockResolvedValueOnce({ data: undefined, response: { status: 401 } })
        .mockRejectedValueOnce(new Error('down')),
    } as unknown as ApiClient

    expect(await loadOwnSubscriptions(client, 'кни', 'topic')).toEqual({ status: 'found', page })
    expect(client.GET).toHaveBeenCalledWith('/api/v1/subscriptions', {
      params: { query: { q: 'кни', type: 'topic' } },
    })
    expect(await unsubscribeMany(client, [books.id, boris.id])).toEqual({ status: 'done', unsubscribed: 2 })
    expect(client.POST).toHaveBeenCalledWith('/api/v1/subscriptions/unsubscribe', {
      body: { blogIds: [books.id, boris.id] },
    })
    expect(await unsubscribeMany(client, [books.id])).toEqual({ status: 'unauthorized' })
    expect(await unsubscribeMany(client, [books.id])).toEqual({ status: 'error' })
  })

  it('drops the rows that went', () => {
    expect(withoutCards([books, boris], [books.id])).toEqual([boris])
  })

  it('is in the account menu, after the bookmarks', () => {
    const ids = accountNav.map((item) => item.id)
    expect(accountNav.find((item) => item.id === 'subscriptions')?.to).toBe('/subscriptions')
    expect(ids.indexOf('subscriptions')).toBe(ids.indexOf('bookmarks') + 1)
  })
})
