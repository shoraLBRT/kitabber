import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { refusalText, warningProblems } from '../src/api/warnings'
import WarningsSection from '../src/components/WarningsSection.vue'

// «Предупреждения» (#187, ADR-0198): a platform moderator puts a warning with an explanation over a post by its link or
// id, sees the warned posts with their explanations, and takes a warning off.
type Call = { method: string; path: string; body: string }
type Answer = { status?: number; body?: unknown } | undefined

function fakeApi(answer: (call: Call) => Answer) {
  const calls: Call[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const url = new URL(input.url)
      const call = { method: input.method, path: url.pathname, body: await input.text() }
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

const postId = '0195f3a0-0000-7000-8000-00000000b001'
const warned = {
  id: postId,
  blogId: '0195f3a0-0000-7000-8000-00000000c001',
  authorAccountId: '0195f3a0-0000-7000-8000-0000000000a1',
  title: 'Громкое заявление',
  published: false,
  warning: 'Факты не подтверждены.',
  warnedAt: '2026-12-04T09:00:00Z',
}
const listPath = '/api/v1/moderation/warnings'
const warningPath = `/api/v1/moderation/posts/${postId}/warning`

describe('WarningsSection', () => {
  it('shows «загрузка», then the warned posts with their explanations', async () => {
    const { api } = fakeApi(() => ({ status: 200, body: [warned] }))
    const wrapper = mount(WarningsSection, { props: { api } })
    expect(wrapper.text()).toContain('Загружаем…')
    await flushPromises()
    const entry = wrapper.get('[data-testid="warned-posts"] li')
    expect(entry.text()).toContain('Громкое заявление')
    expect(entry.text()).toContain('не опубликован')
    expect(entry.get('[data-testid="warned-text"]').text()).toBe('Факты не подтверждены.')
  })

  it('says when there are no warnings and when the list fails', async () => {
    const empty = mount(WarningsSection, { props: { api: fakeApi(() => ({ status: 200, body: [] })).api } })
    await flushPromises()
    expect(empty.text()).toContain('Предупреждений нет.')

    const failing = mount(WarningsSection, { props: { api: fakeApi(() => ({ status: 500, body: {} })).api } })
    await flushPromises()
    expect(failing.get('[role="alert"]').text()).toBe('Список не загрузился.')
  })

  it('puts a warning over the post of a link with the trimmed explanation and reloads the list', async () => {
    const { api, calls } = fakeApi((call) => (call.method === 'GET' ? { status: 200, body: [] } : undefined))
    const wrapper = mount(WarningsSection, { props: { api } })
    await flushPromises()
    await wrapper.get('input').setValue(`https://site.test/u/anna/${postId}-zagolovok`)
    await wrapper.get('textarea').setValue('  Факты не подтверждены.  ')
    expect(wrapper.get('[data-testid="warning-left"]').text()).toBe('Осталось символов: 478')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT')
    expect(put?.path).toBe(warningPath)
    expect(JSON.parse(put?.body ?? '{}')).toEqual({ text: 'Факты не подтверждены.' })
    expect(wrapper.get('[role="status"]').text()).toBe('Предупреждение поставлено.')
    expect(calls.filter((c) => c.path === listPath)).toHaveLength(2)
    expect((wrapper.get('input').element as HTMLInputElement).value).toBe('')
  })

  it('checks the form before calling the API', async () => {
    const { api, calls } = fakeApi(() => ({ status: 200, body: [] }))
    const wrapper = mount(WarningsSection, { props: { api } })
    await flushPromises()
    await wrapper.get('form').trigger('submit')
    expect(wrapper.text()).toContain('Вставьте ссылку на пост или его идентификатор.')
    expect(wrapper.text()).toContain('Напишите пояснение.')
    expect(calls.some((c) => c.method === 'PUT')).toBe(false)
    expect(warningProblems(postId, 'а'.repeat(501)).text).toBe('Не длиннее 500 символов.')
    expect(warningProblems(postId, 'а'.repeat(500))).toEqual({})
  })

  it('takes a warning off and says a refusal in words', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'DELETE'
        ? { status: 409, body: { code: 'moderation.post_deleted' } }
        : { status: 200, body: [warned] },
    )
    const wrapper = mount(WarningsSection, { props: { api } })
    await flushPromises()
    await wrapper.get('[data-testid="warned-posts"] button').trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.method === 'DELETE')?.path).toBe(warningPath)
    expect(wrapper.get('[role="alert"]').text()).toBe('Пост удалён.')
    expect(refusalText('moderation.not_applicable')).toContain('Репост')
    expect(refusalText('403')).toBe('Это может только модератор платформы.')
  })
})
