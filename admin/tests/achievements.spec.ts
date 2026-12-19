import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { newRuleProblems, ruleProblems } from '../src/api/achievements'
import { createApiClient } from '../src/api/client'
import AchievementsSection from '../src/components/AchievementsSection.vue'

// «Ачивки» (#686, ADR-0260): the rules edited in place, turned off, and a new one over a metric the platform counts.
const rules = [
  {
    key: 'first-post',
    title: 'Первая статья',
    description: 'Опубликовал первый пост.',
    metric: 'posts_published',
    threshold: 1,
    position: 10,
    enabled: true,
  },
  {
    key: 'comments-100',
    title: 'Собеседник',
    description: 'Написал 100 комментариев.',
    metric: 'comments_written',
    threshold: 100,
    position: 50,
    enabled: true,
  },
]

type Call = { method: string; path: string; body: string }

function fakeApi(answer: (call: Call) => { status: number; body: unknown }) {
  const calls: Call[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const call = { method: input.method, path: new URL(input.url).pathname, body: await input.text() }
      calls.push(call)
      const { status, body } = answer(call)
      return new Response(JSON.stringify(body), {
        status,
        headers: { 'content-type': status < 400 ? 'application/json' : 'application/problem+json' },
      })
    },
  })
  return { api, calls }
}

describe('the checks of a rule', () => {
  it('mirror what the API takes', () => {
    const draft = { title: 'Три', description: 'Три поста.', threshold: 3, position: 1, enabled: true }
    expect(ruleProblems(draft)).toEqual({})
    expect(
      Object.keys(ruleProblems({ ...draft, title: ' ', description: '', threshold: '', position: 1.5 })),
    ).toEqual(['title', 'description', 'threshold', 'position'])
    expect(Object.keys(ruleProblems({ ...draft, threshold: 1_000_001, position: 1000 }))).toEqual([
      'threshold',
      'position',
    ])
    expect(newRuleProblems({ ...draft, key: 'posts-3', metric: 'posts_published' })).toEqual({})
    expect(Object.keys(newRuleProblems({ ...draft, key: '3 Поста', metric: 'karma' }))).toEqual([
      'key',
      'metric',
    ])
  })
})

describe('AchievementsSection', () => {
  it('edits and turns off a rule in place and keeps the order', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'GET'
        ? { status: 200, body: rules }
        : { status: 200, body: { ...rules[0], ...JSON.parse(call.body) } },
    )
    const wrapper = mount(AchievementsSection, { props: { api } })
    await flushPromises()
    const first = wrapper.find('[data-key="first-post"]')
    expect(first.text()).toContain('first-post · Опубликованные посты')
    const [threshold, position] = first.findAll('input[type="number"]')

    await threshold!.setValue('')
    await first.find('form').trigger('submit')
    expect(first.text()).toContain('Порог — целое число от 1 до 1000000.')
    expect(calls.some((c) => c.method === 'PUT')).toBe(false)

    await threshold!.setValue(3)
    await position!.setValue(60)
    await first.find('input[type="text"]').setValue(' Три статьи ')
    await first.find('input[type="checkbox"]').setValue(false)
    await first.find('form').trigger('submit')
    await flushPromises()

    expect(calls.at(-1)).toMatchObject({ method: 'PUT', path: '/api/v1/admin/achievements/first-post' })
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({
      title: 'Три статьи',
      description: 'Опубликовал первый пост.',
      threshold: 3,
      position: 60,
      enabled: false,
    })
    expect(wrapper.find('[role="status"]').text()).toBe('Ачивка «Три статьи» сохранена.')
    expect(wrapper.findAll('[data-key]').map((e) => e.attributes('data-key'))).toEqual([
      'comments-100',
      'first-post',
    ])
    expect(wrapper.find('[data-key="first-post"]').text()).toContain('выключена')
  })

  it('adds a rule over a counted metric and says when the key is taken', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.method === 'GET') return { status: 200, body: rules }
      const body = JSON.parse(call.body)
      return body.key === 'first-post'
        ? { status: 409, body: { status: 409, code: 'achievements.key_taken' } }
        : { status: 201, body }
    })
    const wrapper = mount(AchievementsSection, { props: { api } })
    await flushPromises()
    const form = wrapper.find('[data-testid="achievement-new"]')
    expect(form.findAll('option:not([disabled])').map((o) => o.attributes('value'))).toEqual([
      'posts_published',
      'comments_written',
      'subscribers_gained',
    ])

    await form.trigger('submit')
    expect(form.text()).toContain('Выберите, что считать.')
    expect(calls).toHaveLength(1)

    const [key, title, description] = form.findAll('input[type="text"]')
    await key!.setValue('first-post')
    await title!.setValue('Десять комментариев')
    await description!.setValue('Написал 10 комментариев.')
    await form.find('select').setValue('comments_written')
    const [threshold, position] = form.findAll('input[type="number"]')
    await threshold!.setValue(10)
    await position!.setValue(45)
    await form.trigger('submit')
    await flushPromises()
    expect(form.text()).toContain('Ачивка с таким ключом уже есть.')

    await key!.setValue('comments-10')
    await form.trigger('submit')
    await flushPromises()
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({
      key: 'comments-10',
      metric: 'comments_written',
      title: 'Десять комментариев',
      description: 'Написал 10 комментариев.',
      threshold: 10,
      position: 45,
      enabled: true,
    })
    expect(wrapper.findAll('[data-key]').map((e) => e.attributes('data-key'))).toEqual([
      'first-post',
      'comments-10',
      'comments-100',
    ])
    expect((key!.element as HTMLInputElement).value).toBe('')
  })

  it('says when the right is missing and when a save is refused', async () => {
    const denied = mount(AchievementsSection, {
      props: { api: fakeApi(() => ({ status: 403, body: { status: 403 } })).api },
    })
    await flushPromises()
    expect(denied.find('[role="alert"]').text()).toBe('Ачивками управляет только администратор.')

    const { api } = fakeApi((call) =>
      call.method === 'GET'
        ? { status: 200, body: rules }
        : {
            status: 404,
            body: { status: 404, code: 'achievements.rule_not_found', detail: 'Такой ачивки нет.' },
          },
    )
    const wrapper = mount(AchievementsSection, { props: { api } })
    await flushPromises()
    await wrapper.find('[data-key="first-post"] form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Такой ачивки нет.')
  })
})
