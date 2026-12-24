import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { ownerName, reactionProblems, renameProblems } from '../src/api/topics'
import { wordProblem } from '../src/api/stop-words'
import DictionariesSection from '../src/components/DictionariesSection.vue'
import TopicsSection from '../src/components/TopicsSection.vue'
import TopicStopWords from '../src/components/TopicStopWords.vue'

// «Темы» and «Справочники» (#168, ADR-0176): the card of a topic with its actions, a merge asked twice, and the set of
// reactions edited in place.
const owner = {
  accountId: '0195f3a0-0000-7000-8000-0000000000a1',
  blogId: 'b1',
  name: 'Алиса',
  nickname: 'alice',
}

function topicView(id: string, fields: Record<string, unknown> = {}) {
  return {
    id,
    name: `Тема ${id}`,
    nickname: `topic_${id}`,
    description: null,
    owner,
    hidden: false,
    mergedIntoId: null,
    subscriberCount: 3,
    createdAt: '2026-11-01T10:00:00Z',
    ...fields,
  }
}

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

const button = (wrapper: ReturnType<typeof mount>, text: string) =>
  wrapper.findAll('button').find((b) => b.text() === text)

describe('topic checks', () => {
  it('mirror what the API takes for a name, an address and a reaction', () => {
    expect(renameProblems('Кино', 'kino')).toEqual({})
    expect(renameProblems(' К ', '/Kino_2')).toEqual({ name: 'Название — от 2 до 25 символов.' })
    expect(Object.keys(renameProblems('Кино', '1kino'))).toEqual(['nickname'])
    expect(reactionProblems('Ура', 1)).toEqual({})
    expect(Object.keys(reactionProblems(' ', 100))).toEqual(['title', 'position'])
    expect(ownerName({ owner })).toBe('Алиса')
    expect(ownerName({ owner: { ...owner, name: null } })).toBe('@alice')
    expect(ownerName({ owner: null })).toBe('Без владельца')
  })
})

describe('TopicsSection', () => {
  function topicsApi(extra: (call: Call) => Answer = () => undefined) {
    return fakeApi((call) => {
      const answer = extra(call)
      if (answer) return answer
      if (call.method === 'GET' && call.path.startsWith('/api/v1/admin/topics?')) {
        const q = new URLSearchParams(call.path.split('?')[1]).get('q')
        const items = q === 'topic_2' ? [topicView('2')] : [topicView('1'), topicView('2')]
        return { status: 200, body: { items, nextCursor: null } }
      }
      return undefined
    })
  }

  it('finds the topics, opens a card and hides the topic', async () => {
    const { api, calls } = topicsApi((call) =>
      call.method === 'PUT' && call.path.endsWith('/visibility')
        ? { status: 200, body: topicView('1', { hidden: true }) }
        : undefined,
    )
    const wrapper = mount(TopicsSection, { props: { api } })
    await flushPromises()
    expect(wrapper.findAll('[data-testid="topic-list"] li')).toHaveLength(2)

    await wrapper.find('[data-testid="topic-list"] button').trigger('click')
    expect(wrapper.find('[data-testid="topic-card"]').text()).toContain('владелец: Алиса')
    await button(wrapper, 'Скрыть тему')!.trigger('click')
    await flushPromises()

    expect(calls.at(-1)).toMatchObject({ method: 'PUT', path: '/api/v1/admin/topics/1/visibility' })
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({ hidden: true })
    expect(wrapper.find('[role="status"]').text()).toBe('Тема скрыта.')
    expect(button(wrapper, 'Показать тему')).toBeDefined()
    expect(wrapper.find('[data-testid="topic-list"]').text()).toContain('скрыта')
  })

  it('checks a rename before sending it and shows what the API refused', async () => {
    const { api, calls } = topicsApi((call) =>
      call.method === 'PUT' && call.path.endsWith('/name')
        ? {
            status: 400,
            body: { status: 400, errors: { nickname: ['Этот адрес уже занят блогом или темой.'] } },
          }
        : undefined,
    )
    const wrapper = mount(TopicsSection, { props: { api } })
    await flushPromises()
    await wrapper.find('[data-testid="topic-list"] button').trigger('click')

    await wrapper.find('#topic-address').setValue('1bad')
    await wrapper.findAll('form')[1]!.trigger('submit')
    expect(wrapper.text()).toContain('Адрес — от 3 до 32')
    expect(calls.some((c) => c.method === 'PUT')).toBe(false)

    await wrapper.find('#topic-address').setValue('taken')
    await wrapper.findAll('form')[1]!.trigger('submit')
    await flushPromises()
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({ name: 'Тема 1', nickname: 'taken' })
    expect(wrapper.find('[role="alert"]').text()).toBe('Этот адрес уже занят блогом или темой.')
  })

  it('gives a topic away only after the second click', async () => {
    const { api, calls } = topicsApi((call) =>
      call.method === 'PUT' && call.path.endsWith('/owner')
        ? { status: 200, body: topicView('1', { owner: { ...owner, name: 'Борис', nickname: 'boris' } }) }
        : undefined,
    )
    const wrapper = mount(TopicsSection, { props: { api } })
    await flushPromises()
    await wrapper.find('[data-testid="topic-list"] button').trigger('click')

    await wrapper.find('#topic-owner').setValue('@boris')
    await wrapper.findAll('form')[2]!.trigger('submit')
    expect(wrapper.text()).toContain('Тема перейдёт к @boris без его согласия')
    expect(calls.some((c) => c.path.endsWith('/owner'))).toBe(false)
    await wrapper.findAll('form')[2]!.trigger('submit')
    await flushPromises()

    expect(JSON.parse(calls.at(-1)!.body)).toEqual({ nickname: '@boris' })
    expect(wrapper.find('[role="status"]').text()).toBe('Тема передана: Борис.')
  })

  it('merges only after two confirmations and shows the merged card', async () => {
    const { api, calls } = topicsApi((call) => {
      if (call.method === 'POST' && call.path.endsWith('/merge'))
        return { status: 200, body: topicView('2', { subscriberCount: 5 }) }
      if (call.method === 'GET' && call.path === '/api/v1/admin/topics/1')
        return { status: 200, body: topicView('1', { nickname: null, hidden: true, mergedIntoId: '2' }) }
      return undefined
    })
    const wrapper = mount(TopicsSection, { props: { api } })
    await flushPromises()
    await wrapper.find('[data-testid="topic-list"] button').trigger('click')

    await wrapper.find('#topic-into').setValue('/topic_2')
    await wrapper.findAll('form')[3]!.trigger('submit')
    await flushPromises()
    expect(wrapper.find('[data-testid="merge-confirm"]').text()).toContain('Объединить «Тема 1» с «Тема 2»?')
    await button(wrapper, 'Да, объединить')!.trigger('click')
    expect(wrapper.find('[data-testid="merge-confirm"]').text()).toContain('Это нельзя отменить.')
    expect(calls.some((c) => c.path.endsWith('/merge'))).toBe(false)
    await button(wrapper, 'Объединить навсегда')!.trigger('click')
    await flushPromises()

    const sent = calls.find((c) => c.path.endsWith('/merge'))
    expect(JSON.parse(sent!.body)).toEqual({ intoTopicId: '2' })
    expect(wrapper.find('[role="status"]').text()).toBe('«Тема 1» объединена с «Тема 2».')
    expect(wrapper.find('[data-testid="topic-merged"]').exists()).toBe(true)
    expect(wrapper.findAll('[data-testid="topic-list"] li')).toHaveLength(1)
  })

  it('tells a moderator that the topics are an admin’s', async () => {
    const { api } = fakeApi(() => ({ status: 403, body: { status: 403 } }))
    const wrapper = mount(TopicsSection, { props: { api } })
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Темами управляет только администратор.')
  })
})

describe('DictionariesSection', () => {
  const entries = [
    { code: 'like', title: 'Нравится', position: 1, enabled: true, hasPicture: true },
    { code: 'heart', title: 'Тепло', position: 2, enabled: true, hasPicture: true },
  ]

  it('edits a reaction in place and keeps the order', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.path.endsWith('/topic-stop-words')) return { status: 200, body: [] }
      if (call.method === 'GET') return { status: 200, body: entries }
      return { status: 200, body: { ...entries[0], ...JSON.parse(call.body), code: 'like' } }
    })
    const wrapper = mount(DictionariesSection, { props: { api } })
    await flushPromises()
    const like = wrapper.find('[data-code="like"]')

    await like.find('input[type="text"]').setValue(' ')
    await like.find('form').trigger('submit')
    expect(like.text()).toContain('Название — от 1 до 40 символов.')
    expect(calls.some((c) => c.method === 'PUT')).toBe(false)

    await like.find('input[type="text"]').setValue('Лайк')
    await like.find('input[type="number"]').setValue(5)
    await like.find('input[type="checkbox"]').setValue(false)
    await like.find('form').trigger('submit')
    await flushPromises()

    expect(calls.at(-1)).toMatchObject({ method: 'PUT', path: '/api/v1/admin/dictionaries/reactions/like' })
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({ title: 'Лайк', position: 5, enabled: false })
    expect(wrapper.find('[role="status"]').text()).toBe('«Лайк» сохранена.')
    expect(wrapper.findAll('[data-code]').map((e) => e.attributes('data-code'))).toEqual(['heart', 'like'])
  })

  it('says why the last reaction stays and when the right is missing', async () => {
    const { api } = fakeApi((call) =>
      call.method === 'GET'
        ? { status: 200, body: call.path.endsWith('/topic-stop-words') ? [] : entries }
        : { status: 409, body: { status: 409, code: 'reactions.set_last_enabled' } },
    )
    const wrapper = mount(DictionariesSection, { props: { api } })
    await flushPromises()
    await wrapper.find('[data-code="like"] form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Хотя бы одна реакция должна предлагаться.')

    const denied = mount(DictionariesSection, {
      props: { api: fakeApi(() => ({ status: 403, body: { status: 403 } })).api },
    })
    await flushPromises()
    expect(denied.find('[role="alert"]').text()).toBe('Справочники ведёт только администратор.')
  })
})

describe('TopicStopWords', () => {
  const words = [
    { word: 'admin', addedAt: '2026-12-01T10:00:00Z' },
    { word: 'официальн', addedAt: '2026-12-01T10:00:00Z' },
  ]
  const shown = (wrapper: ReturnType<typeof mount>) =>
    wrapper.findAll('li').map((li) => li.find('span span').text())

  it('takes one word of 2 to 32 letters and digits', () => {
    for (const good of ['казино', ' Ёлка ', 'админ*', '18', 'я'.repeat(32)])
      expect(wordProblem(good)).toBeNull()
    for (const bad of ['', ' ', '*', 'я', 'два слова', 'site_admin', 'я'.repeat(33)])
      expect(wordProblem(bad)).toBe('Одно слово: от 2 до 32 букв и цифр, без пробелов и знаков.')
  })

  it('adds a word in its place and says when it is in the list already', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.method === 'GET') return { status: 200, body: words }
      return JSON.parse(call.body).word === 'Admin'
        ? { status: 409, body: { status: 409, code: 'blogs.stop_word_exists' } }
        : { status: 201, body: { word: 'казино', addedAt: '2026-12-24T10:00:00Z' } }
    })
    const wrapper = mount(TopicStopWords, { props: { api } })
    await flushPromises()

    await wrapper.find('input').setValue('два слова')
    await wrapper.find('form').trigger('submit')
    expect(wrapper.find('#stop-word-hint').text()).toContain('Одно слово')
    expect(calls.some((c) => c.method === 'POST')).toBe(false)

    await wrapper.find('input').setValue('Admin')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Это слово уже в списке.')

    await wrapper.find('input').setValue(' Казино ')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.at(-1)).toMatchObject({
      method: 'POST',
      path: '/api/v1/admin/dictionaries/topic-stop-words',
    })
    expect(JSON.parse(calls.at(-1)!.body)).toEqual({ word: 'Казино' })
    expect(wrapper.find('[role="status"]').text()).toBe('«казино» добавлено.')
    expect(shown(wrapper)).toEqual(['admin', 'казино', 'официальн'])
  })

  it('removes a word after a second press and says what an empty list means', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'GET' ? { status: 200, body: [words[1]] } : undefined,
    )
    const wrapper = mount(TopicStopWords, { props: { api } })
    await flushPromises()

    await button(wrapper, 'Удалить')!.trigger('click')
    expect(calls.some((c) => c.method === 'DELETE')).toBe(false)
    await button(wrapper, 'Да, удалить')!.trigger('click')
    await flushPromises()

    expect(calls.at(-1)).toMatchObject({
      method: 'DELETE',
      path: `/api/v1/admin/dictionaries/topic-stop-words/${encodeURIComponent('официальн')}`,
    })
    expect(wrapper.find('[role="status"]').text()).toBe('«официальн» удалено.')
    expect(wrapper.text()).toContain('Список пуст: ограничений нет, кроме адресов страниц сайта.')
  })

  it('tells a moderator that the list is an admin’s', async () => {
    const { api } = fakeApi(() => ({ status: 403, body: { status: 403 } }))
    const wrapper = mount(TopicStopWords, { props: { api } })
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Стоп-лист ведёт только администратор.')
  })
})
