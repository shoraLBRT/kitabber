import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { kindTitle, refusalText } from '../src/api/appeals'
import AppealsSection from '../src/components/AppealsSection.vue'

// «Обжалования» (#180, ADR-0192): a moderator reads the appeals that wait, answers the author and overturns or upholds
// the decision; the list empties as they are decided, and a refusal of the API — the moderator's own decision, one
// decided already — is said in words.
type Call = { method: string; path: string; body: string }
type Answer = { status?: number; body?: unknown } | undefined

function fakeApi(answer: (call: Call) => Answer) {
  const calls: Call[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const url = new URL(input.url)
      const call = { method: input.method, path: url.pathname + url.search, body: await input.text() }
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

const appealOf = (id: string, overrides: Record<string, unknown> = {}) => ({
  id,
  subject: 'sanction',
  subjectId: '0195f3a0-0000-7000-8000-00000000c001',
  kind: 'unpublishing',
  postId: '0195f3a0-0000-7000-8000-00000000b001',
  reason: 'spam',
  authorAccountId: '0195f3a0-0000-7000-8000-0000000000a1',
  text: 'Это обзор, а не реклама',
  filedAt: '2026-12-04T09:15:00Z',
  outcome: null,
  answer: null,
  decidedAt: null,
  note: 'Реклама',
  until: null,
  ...overrides,
})

const first = '0195f3a0-0000-7000-8000-00000000d001'
const second = '0195f3a0-0000-7000-8000-00000000d002'

describe('AppealsSection', () => {
  it('overturns one appeal with the answer and upholds another', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.method === 'GET')
        return {
          status: 200,
          body: [
            appealOf(first, { commentText: 'Купите здесь' }),
            appealOf(second, { subject: 'ban', kind: 'general', postId: null }),
          ],
        }
      const outcome = JSON.parse(call.body).outcome
      return { status: 200, body: appealOf(call.path.split('/')[5]!, { outcome }) }
    })
    const wrapper = mount(AppealsSection, { props: { api } })
    await flushPromises()
    const entries = wrapper.findAll('[data-testid="appeals"] li')
    expect(entries).toHaveLength(2)
    expect(entries[0]!.text()).toContain('Снят с публикации')
    expect(entries[0]!.text()).toContain('Модератор: Реклама')
    expect(entries[0]!.text()).toContain('Комментарий: Купите здесь')
    expect(entries[0]!.text()).toContain('Это обзор, а не реклама')
    expect(entries[1]!.text()).toContain('Бан')

    await entries[0]!.get('textarea').setValue('  Ошиблись, простите  ')
    await entries[0]!
      .findAll('button')
      .find((b) => b.text() === 'Отменить решение')!
      .trigger('click')
    await flushPromises()
    const overturn = calls.find((c) => c.method === 'POST')!
    expect(overturn.path).toBe(`/api/v1/moderation/appeals/${first}/decision`)
    expect(JSON.parse(overturn.body)).toEqual({ outcome: 'overturned', answer: 'Ошиблись, простите' })
    expect(wrapper.get('[role="status"]').text()).toContain('Решение отменено')

    await wrapper
      .findAll('[data-testid="appeals"] button')
      .find((b) => b.text() === 'Оставить в силе')!
      .trigger('click')
    await flushPromises()
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({ outcome: 'upheld', answer: null })
    expect(wrapper.text()).toContain('Обжалований нет.')
  })

  it('says why the API refused the decision', async () => {
    const { api } = fakeApi((call) =>
      call.method === 'GET'
        ? { status: 200, body: [appealOf(first)] }
        : { status: 403, body: { code: 'moderation.appeal_own_decision' } },
    )
    const wrapper = mount(AppealsSection, { props: { api } })
    await flushPromises()
    await wrapper
      .findAll('button')
      .find((b) => b.text() === 'Оставить в силе')!
      .trigger('click')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe(
      'Это обжалование вашего решения: его рассматривает другой модератор.',
    )
    expect(wrapper.findAll('[data-testid="appeals"] li')).toHaveLength(1)
  })

  it('says the list is empty or did not load', async () => {
    const empty = mount(AppealsSection, { props: { api: fakeApi(() => ({ status: 200, body: [] })).api } })
    await flushPromises()
    expect(empty.text()).toContain('Обжалований нет.')
    const broken = mount(AppealsSection, { props: { api: fakeApi(() => ({ status: 500, body: {} })).api } })
    await flushPromises()
    expect(broken.get('[role="alert"]').text()).toBe('Список не загрузился.')
  })

  it('names the kinds and the refusals', () => {
    expect(kindTitle('messages')).toBe('Запрет сообщений')
    expect(kindTitle('new_kind')).toBe('new_kind')
    expect(refusalText('moderation.appeal_already_decided')).toContain('окончательное')
  })
})
