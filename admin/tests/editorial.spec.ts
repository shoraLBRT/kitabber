import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { postProblem, refusalText } from '../src/api/editorial'
import EditorialSection from '../src/components/EditorialSection.vue'

// «Редакция» (#183, ADR-0194): the editorial staff marks a post a material of the platform and pins one on the main
// feeds by its link or id, sees the pinned post and the marked ones, and takes the pin and the marks off.
type Call = { method: string; path: string }
type Answer = { status?: number; body?: unknown } | undefined

function fakeApi(answer: (call: Call) => Answer) {
  const calls: Call[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const url = new URL(input.url)
      const call = { method: input.method, path: url.pathname }
      calls.push(call)
      const { status = 204, body } = answer(call) ?? {}
      return new Response(status === 204 ? null : JSON.stringify(body ?? null), {
        status,
        headers: { 'content-type': status < 400 ? 'application/json' : 'application/problem+json' },
      })
    },
  })
  return { api, calls }
}

const pinnedId = '0195f3a0-0000-7000-8000-00000000b001'
const markedId = '0195f3a0-0000-7000-8000-00000000b002'
const post = (id: string, title: string, editorialAt: string | null, homePinnedAt: string | null) => ({
  id,
  blogId: '0195f3a0-0000-7000-8000-00000000c001',
  authorAccountId: '0195f3a0-0000-7000-8000-0000000000a1',
  title,
  published: true,
  editorialAt,
  homePinnedAt,
})
const list = [
  post(pinnedId, 'Правила обновлены', null, '2026-12-04T09:00:00Z'),
  post(markedId, 'Итоги месяца', '2026-12-03T09:00:00Z', null),
]
const listPath = '/api/v1/moderation/editorial'

describe('EditorialSection', () => {
  it('shows «загрузка», then the pinned post and the materials', async () => {
    const { api } = fakeApi(() => ({ status: 200, body: list }))
    const wrapper = mount(EditorialSection, { props: { api } })
    expect(wrapper.text()).toContain('Загружаем…')
    await flushPromises()
    expect(wrapper.get('[data-testid="editorial-pinned"]').text()).toContain('Правила обновлены')
    expect(wrapper.get('[data-testid="editorial-posts"]').text()).toContain('Итоги месяца')
    expect(wrapper.get('[data-testid="editorial-posts"]').text()).not.toContain('Правила обновлены')
  })

  it('says which materials the widget of the site shows: the five latest published ones (E08-11)', async () => {
    const materials = Array.from({ length: 7 }, (_, n) => ({
      ...post(
        `0195f3a0-0000-7000-8000-00000000d00${n}`,
        `Материал ${n}`,
        `2026-12-0${7 - n}T09:00:00Z`,
        null,
      ),
      published: n !== 1,
    }))
    const wrapper = mount(EditorialSection, {
      props: { api: fakeApi(() => ({ status: 200, body: materials })).api },
    })
    await flushPromises()
    expect(wrapper.get('[data-testid="editorial-widget-hint"]').text()).toContain('Материалы редакции')
    const shown = wrapper
      .findAll('[data-testid="editorial-posts"] li')
      .filter((entry) => entry.find('[data-testid="editorial-in-widget"]').exists())
      .map((entry) => entry.get('.editorial__title').text())
    expect(shown).toEqual(['Материал 0', 'Материал 2', 'Материал 3', 'Материал 4', 'Материал 5'])
  })

  it('says when nothing is pinned or marked, and when the list fails', async () => {
    const empty = mount(EditorialSection, { props: { api: fakeApi(() => ({ status: 200, body: [] })).api } })
    await flushPromises()
    expect(empty.text()).toContain('Ничего не закреплено.')
    expect(empty.text()).toContain('Материалов редакции пока нет.')

    const broken = mount(EditorialSection, { props: { api: fakeApi(() => ({ status: 500, body: {} })).api } })
    await flushPromises()
    expect(broken.get('[role="alert"]').text()).toBe('Список не загрузился.')
  })

  it('pins a post by its link and marks one by its id', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'GET' ? { status: 200, body: list } : undefined,
    )
    const wrapper = mount(EditorialSection, { props: { api } })
    await flushPromises()

    await wrapper.get('input').setValue(`https://example.test/u/anna/${markedId}-itogi`)
    await wrapper
      .findAll('button')
      .find((b) => b.text() === 'Закрепить на главной')!
      .trigger('click')
    await flushPromises()
    expect(calls).toContainEqual({ method: 'PUT', path: `/api/v1/moderation/posts/${markedId}/home-pin` })
    expect(wrapper.get('[role="status"]').text()).toBe('Пост закреплён вверху главной.')

    await wrapper.get('input').setValue(pinnedId)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(calls).toContainEqual({ method: 'PUT', path: `/api/v1/moderation/posts/${pinnedId}/editorial` })
    expect(calls.filter((c) => c.path === listPath)).toHaveLength(3)
  })

  it('takes the pin and a mark off', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'GET' ? { status: 200, body: list } : undefined,
    )
    const wrapper = mount(EditorialSection, { props: { api } })
    await flushPromises()

    await wrapper.get('[data-testid="editorial-pinned"] button').trigger('click')
    await flushPromises()
    expect(calls).toContainEqual({ method: 'DELETE', path: `/api/v1/moderation/posts/${pinnedId}/home-pin` })
    await wrapper.get('[aria-label="Снять пометку редакции: Итоги месяца"]').trigger('click')
    await flushPromises()
    expect(calls).toContainEqual({ method: 'DELETE', path: `/api/v1/moderation/posts/${markedId}/editorial` })
    expect(wrapper.get('[role="status"]').text()).toBe('Пометка редакции снята.')
  })

  it('catches a field without a post and says why the API refused', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'GET'
        ? { status: 200, body: [] }
        : { status: 409, body: { status: 409, code: 'moderation.not_applicable' } },
    )
    const wrapper = mount(EditorialSection, { props: { api } })
    await flushPromises()

    await wrapper.get('form').trigger('submit')
    expect(wrapper.text()).toContain('Вставьте ссылку на пост или его идентификатор.')
    expect(calls.filter((c) => c.method !== 'GET')).toHaveLength(0)

    await wrapper.get('input').setValue(markedId)
    await wrapper
      .findAll('button')
      .find((b) => b.text() === 'Закрепить на главной')!
      .trigger('click')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe(
      'Закрепить можно только опубликованный пост, не репост.',
    )
    expect(postProblem('abc')).not.toBeNull()
    expect(refusalText('403')).toBe('Это может только редакция.')
  })
})
