// E04-11 (#124, ADR-0132): the section «Черновики» — the rows in the order the API gives (last edited first), each
// opening the editor; deleting only after the dialog confirms; the states (loading, error with «Повторить», empty,
// «Показать ещё»); the API helpers and forgetting every browser record of a deleted draft. Against the fake API in both
// profiles: e2e/own-drafts.spec.ts.
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import DraftList, { type DraftListState } from '../../components/drafts/DraftList.vue'
import { appendDraftCards, draftEditorPath, loadOwnDrafts, type DraftCard } from '../../api/drafts'
import { createApiClient } from '../../api/client'
import { forgetAllPostDrafts, postDraftKey } from '../../utils/post-draft'

const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' }, teleport: true }

const newer: DraftCard = {
  id: '0195f3a0-0000-7000-8000-0000000000d2',
  blogId: '0195f3a0-0000-7000-8000-0000000000b1',
  title: 'Про котов',
  excerpt: 'Первая строка',
  createdAt: '2026-11-20T10:00:00Z',
  updatedAt: '2026-11-28T09:30:00Z',
  revision: 3,
  publishedAt: null,
}
const older: DraftCard = {
  ...newer,
  id: '0195f3a0-0000-7000-8000-0000000000d1',
  title: null,
  excerpt: '',
  updatedAt: '2026-11-21T08:00:00Z',
}

let wrapper: ReturnType<typeof mount> | undefined
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

function mountList(state: DraftListState, props: Record<string, unknown> = {}) {
  wrapper = mount(DraftList, { props: { state, ...props }, attachTo: document.body, global: { stubs } })
  return wrapper
}

const found = (cards: DraftCard[], hasMore = false): DraftListState => ({ status: 'found', cards, hasMore })

describe('DraftList', () => {
  it('shows the drafts in the given order, each opening its editor, with the edit date', () => {
    const list = mountList(found([newer, older]))

    const rows = list.findAll('[data-testid="draft"]')
    expect(rows.map((row) => row.get('[data-testid="draft-title"]').text())).toEqual([
      'Про котов',
      'Без заголовка',
    ])
    expect(rows.map((row) => row.get('[data-testid="draft-excerpt"]').text())).toEqual([
      'Первая строка',
      'Пока без текста',
    ])
    expect(rows.map((row) => row.get('[data-testid="draft-open"]').attributes('href'))).toEqual([
      `/write?draft=${newer.id}`,
      `/write?draft=${older.id}`,
    ])
    expect(rows[0]!.get('[data-testid="draft-edited"]').text()).toBe('Изменён 28 ноября в 09:30')
    expect(rows[0]!.get('[data-testid="draft-edited"]').attributes('datetime')).toBe(newer.updatedAt)
  })

  // E07-08 (ADR-0155): a post its author took off is in the section again, marked so.
  it('marks a post taken off and no other draft', () => {
    const takenOff: DraftCard = { ...older, publishedAt: '2026-11-20T10:00:00Z' }
    const rows = mountList(found([newer, takenOff])).findAll('[data-testid="draft"]')
    expect(rows[0]!.find('[data-testid="draft-unpublished"]').exists()).toBe(false)
    expect(rows[1]!.get('[data-testid="draft-unpublished"]').text()).toBe('Снят с публикации')
  })

  it('deletes only after the dialog confirms', async () => {
    const list = mountList(found([newer, older]))

    await list.findAll('[data-testid="draft-delete"]')[1]!.trigger('click')
    expect(list.emitted('delete')).toBeUndefined()
    expect(document.body.textContent).toContain('Удалить черновик?')

    await list.get('[data-testid="draft-delete-confirm"]').trigger('click')
    expect(list.emitted('delete')).toEqual([[older.id]])
  })

  it('does not delete when the dialog is cancelled', async () => {
    const list = mountList(found([newer]))

    await list.get('[data-testid="draft-delete"]').trigger('click')
    const cancel = list.findAll('button').find((button) => button.text() === 'Отмена')
    await cancel!.trigger('click')

    expect(list.find('[data-testid="draft-delete-confirm"]').exists()).toBe(false)
    expect(list.emitted('delete')).toBeUndefined()
  })

  it('names the draft on its delete button and waits while it is deleted', () => {
    const list = mountList(found([newer]), { deleting: newer.id })

    const button = list.get('[data-testid="draft-delete"]')
    expect(button.attributes('aria-label')).toBe('Удалить черновик «Про котов»')
    expect(button.attributes('aria-busy')).toBe('true')
  })

  it('shows skeletons while loading, an error with «Повторить», and an empty state with «Написать»', async () => {
    expect(mountList({ status: 'loading' }).find('[data-testid="drafts-loading"]').exists()).toBe(true)

    const failed = mountList({ status: 'error' })
    expect(failed.text()).toContain('Не удалось загрузить черновики.')
    await failed.get('[data-testid="drafts-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)

    const empty = mountList(found([]))
    expect(empty.get('[data-testid="drafts-empty"]').text()).toContain('Черновиков нет.')
    expect(empty.get('[data-testid="drafts-write"]').attributes('href')).toBe('/write')
  })

  it('reads the next page with «Показать ещё» and offers it again after a failure', async () => {
    const list = mountList(found([newer], true))
    await list.get('[data-testid="drafts-more"]').trigger('click')
    expect(list.emitted('more')).toHaveLength(1)

    const failed = mountList(found([newer], true), { moreFailed: true })
    expect(failed.get('[role="alert"]').text()).toBe('Не удалось загрузить следующие черновики.')
    expect(failed.get('[data-testid="drafts-more"]').text()).toBe('Повторить')
    expect(
      mountList(found([newer]))
        .find('[data-testid="drafts-more"]')
        .exists(),
    ).toBe(false)
  })
})

describe('the drafts API', () => {
  function clientAnswering(status: number, answer: unknown) {
    const fetch = vi.fn(async (request: Request) => {
      void request
      return new Response(JSON.stringify(answer), { status, headers: { 'content-type': 'application/json' } })
    })
    return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
  }

  it('reads a page after the cursor, and a failure is an error', async () => {
    const page = { items: [newer], nextCursor: 'next' }
    const { client, fetch } = clientAnswering(200, page)

    expect(await loadOwnDrafts(client, 'abc')).toEqual({ status: 'found', page })
    const url = new URL((fetch.mock.calls[0]![0] as Request).url)
    expect(`${url.pathname}${url.search}`).toBe('/api/v1/posts/drafts?cursor=abc')
    expect(await loadOwnDrafts(clientAnswering(500, {}).client)).toEqual({ status: 'error' })
  })

  it('adds the next page without repeating a shown draft, and builds the editor address', () => {
    expect(appendDraftCards([newer], { items: [newer, older], nextCursor: null })).toEqual([newer, older])
    expect(draftEditorPath(newer.id)).toBe(`/write?draft=${newer.id}`)
  })

  it('forgets every browser record of a deleted draft and keeps the others', () => {
    localStorage.clear()
    localStorage.setItem(postDraftKey(newer.id, 'a'), '{}')
    localStorage.setItem(postDraftKey(newer.id, 'b'), '{}')
    localStorage.setItem(postDraftKey(older.id, 'a'), '{}')
    localStorage.setItem(postDraftKey(null, 'a'), '{}')

    forgetAllPostDrafts(localStorage, newer.id)

    expect(Object.keys(localStorage).sort()).toEqual(
      [postDraftKey(null, 'a'), postDraftKey(older.id, 'a')].sort(),
    )
    localStorage.clear()
  })
})
