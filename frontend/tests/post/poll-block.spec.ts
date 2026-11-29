import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { ref } from 'vue'
import { createApiClient } from '../../api/client'
import { loadPoll, pollShares, votePoll, type PollView } from '../../api/polls'
import PollBlock from '../../components/post/PollBlock.vue'
import type { PollData } from '../../utils/polls'
import { postPreviewKey } from '../../utils/post-preview'

// E05-16, ADR-0146: a poll on the post page — the options for a guest with «Войдите, чтобы проголосовать», the choice
// for a reader, the counts only after the vote (a new vote replaces it, «Отменить голос» takes it back), the states of
// loading and error; and the API's answers behind it. The whole page against the fake API is in e2e/poll.spec.ts.

const poll: PollData = {
  poll: '0195f3a0-0000-7000-8000-0000000000a1',
  question: 'Чай или кофе?',
  options: [
    { id: '0195f3a0-0000-7000-8000-0000000000a2', text: 'Чай' },
    { id: '0195f3a0-0000-7000-8000-0000000000a3', text: 'Кофе' },
  ],
  anonymous: false,
  multiple: false,
}
const [tea, coffee] = poll.options.map((o) => o.id) as [string, string]

const hidden: PollView = { id: poll.poll, anonymous: false, multiple: false, mine: [], results: null }

function counted(mine: string[], votes: [number, number]): PollView {
  const voters = votes[0] + votes[1]
  return {
    ...hidden,
    mine,
    results: {
      voters,
      options: [
        { id: tea, votes: votes[0], percent: Math.round((votes[0] * 100) / voters) },
        { id: coffee, votes: votes[1], percent: Math.round((votes[1] * 100) / voters) },
      ],
    },
  }
}

function setUp(options: {
  signedIn?: boolean
  answers: ((request: { url: string; body?: unknown }) => unknown)[]
}) {
  const requests: { url: string; body?: unknown }[] = []
  const signIns: string[] = []
  const toasts: string[] = []
  vi.stubGlobal('useAccount', () => ref({ signedIn: options.signedIn ?? true }))
  vi.stubGlobal('useRequireAccount', () => (action: string, run: () => void) => {
    if (options.signedIn ?? true) run()
    else signIns.push(action)
  })
  vi.stubGlobal('useToast', () => ({ show: (message: string) => toasts.push(message) }))
  vi.stubGlobal(
    '$fetch',
    vi.fn(async (url: string, init?: { body?: unknown }) => {
      const request = { url, body: init?.body }
      requests.push(request)
      const answer = options.answers.shift()
      if (!answer) throw new Error(`no answer for ${url}`)
      return answer(request)
    }),
  )
  const wrapper = mount(PollBlock, { props: { poll } })
  return { wrapper, requests, signIns, toasts }
}

const testid = (id: string) => `[data-testid="${id}"]`

afterEach(() => {
  vi.unstubAllGlobals()
})

describe('PollBlock', () => {
  // E05-23 (ADR-0149): in the preview of a draft the poll is drawn as on the page and cannot be voted in.
  it('in the preview shows the options, asks nothing and cannot be voted in', async () => {
    const fetch = vi.fn()
    vi.stubGlobal('useAccount', () => ref({ signedIn: true }))
    vi.stubGlobal('useRequireAccount', () => () => undefined)
    vi.stubGlobal('useToast', () => ({ show: () => undefined }))
    vi.stubGlobal('$fetch', fetch)
    const wrapper = mount(PollBlock, {
      props: { poll },
      global: { provide: { [postPreviewKey as symbol]: true } },
    })
    await flushPromises()

    expect(fetch).not.toHaveBeenCalled()
    expect(wrapper.attributes('data-state')).toBe('preview')
    expect(wrapper.attributes('aria-busy')).toBe('false')
    expect(wrapper.findAll(testid('poll-option')).map((o) => o.text())).toEqual(['Чай', 'Кофе'])
    expect(wrapper.get('fieldset').attributes('disabled')).toBeDefined()
    expect(wrapper.find(testid('poll-vote')).exists()).toBe(false)
    expect(wrapper.get(testid('poll-preview')).text()).toBe('В предпросмотре голосовать нельзя.')
  })

  it('shows a guest the options without counts and asks to sign in', async () => {
    const { wrapper, signIns } = setUp({
      signedIn: false,
      answers: [() => ({ status: 'found', view: hidden })],
    })
    await flushPromises()

    expect(wrapper.get('figcaption').text()).toBe('Чай или кофе?')
    expect(wrapper.findAll(testid('poll-option')).map((o) => o.text())).toEqual(['Чай', 'Кофе'])
    expect(wrapper.find(testid('poll-results')).exists()).toBe(false)
    await wrapper.get(testid('poll-sign-in')).trigger('click')
    expect(signIns).toEqual([`poll:${poll.poll}`])
  })

  it('shows the counts only after the vote, and a new vote replaces the old one', async () => {
    const { wrapper, requests } = setUp({
      answers: [
        () => ({ status: 'found', view: hidden }),
        () => ({ status: 'done', view: counted([coffee], [2, 1]) }),
        () => ({ status: 'done', view: counted([tea], [3, 0]) }),
      ],
    })
    await flushPromises()
    expect(wrapper.get('figure').attributes('data-state')).toBe('vote')
    expect(wrapper.get(testid('poll-vote')).attributes('disabled')).toBeDefined()

    await wrapper.findAll('input[type="radio"]')[1]!.setValue(true)
    await wrapper.get(testid('poll-vote')).trigger('click')
    await flushPromises()

    expect(requests[1]).toEqual({ url: '/bff/poll-vote', body: { id: poll.poll, options: [coffee] } })
    expect(wrapper.get('figure').attributes('data-state')).toBe('results')
    expect(wrapper.findAll(testid('poll-percent')).map((p) => p.text())).toEqual(['67%', '33%'])
    expect(wrapper.get(testid('poll-voters')).text()).toBe('Проголосовали: 3')
    expect(wrapper.findAll(testid('poll-result'))[1]!.text()).toContain('Ваш выбор')

    await wrapper.get(testid('poll-change')).trigger('click')
    expect((wrapper.findAll('input[type="radio"]')[1]!.element as HTMLInputElement).checked).toBe(true)
    await wrapper.findAll('input[type="radio"]')[0]!.setValue(true)
    await wrapper.get(testid('poll-vote')).trigger('click')
    await flushPromises()

    expect(requests[2]!.body).toEqual({ id: poll.poll, options: [tea] })
    expect(wrapper.findAll(testid('poll-percent')).map((p) => p.text())).toEqual(['100%', '0%'])
  })

  it('takes the vote back and hides the counts again', async () => {
    const { wrapper, requests } = setUp({
      answers: [
        () => ({ status: 'found', view: counted([tea], [1, 0]) }),
        () => ({ status: 'done', view: hidden }),
      ],
    })
    await flushPromises()

    await wrapper.get(testid('poll-retract')).trigger('click')
    await flushPromises()

    expect(requests[1]!.body).toEqual({ id: poll.poll, options: [] })
    expect(wrapper.get('figure').attributes('data-state')).toBe('vote')
  })

  it('lets several options be picked in a multiple-choice poll and says the poll is anonymous', async () => {
    const requests: unknown[] = []
    vi.stubGlobal('useAccount', () => ref({ signedIn: true }))
    vi.stubGlobal('useRequireAccount', () => (_: string, run: () => void) => run())
    vi.stubGlobal('useToast', () => ({ show: () => {} }))
    vi.stubGlobal(
      '$fetch',
      vi.fn(async (url: string, init?: { body?: unknown }) => {
        requests.push(init?.body)
        return url === '/bff/poll' ? { status: 'found', view: hidden } : { status: 'error' }
      }),
    )
    const wrapper = mount(PollBlock, { props: { poll: { ...poll, multiple: true, anonymous: true } } })
    await flushPromises()

    expect(wrapper.get(testid('poll-anonymous')).text()).toBe('Анонимный опрос')
    const boxes = wrapper.findAll('input[type="checkbox"]')
    await boxes[0]!.setValue(true)
    await boxes[1]!.setValue(true)
    await wrapper.get(testid('poll-vote')).trigger('click')
    await flushPromises()

    expect(requests[1]).toEqual({ id: poll.poll, options: [tea, coffee] })
  })

  it('says a failed vote and keeps the choice', async () => {
    const { wrapper, toasts } = setUp({
      answers: [
        () => ({ status: 'found', view: hidden }),
        () => ({ status: 'refused', message: 'Слишком часто' }),
      ],
    })
    await flushPromises()
    await wrapper.findAll('input[type="radio"]')[0]!.setValue(true)

    await wrapper.get(testid('poll-vote')).trigger('click')
    await flushPromises()

    expect(toasts).toEqual(['Слишком часто'])
    expect(wrapper.get('figure').attributes('data-state')).toBe('vote')
  })

  it('shows the loading state, then an error with «Повторить» that reads again', async () => {
    const { wrapper } = setUp({
      answers: [() => ({ status: 'error' }), () => ({ status: 'found', view: counted([], [1, 1]) })],
    })
    expect(wrapper.get('figure').attributes('data-state')).toBe('loading')
    await flushPromises()
    expect(wrapper.get('figure').attributes('data-state')).toBe('error')

    await wrapper.get(testid('poll-retry')).trigger('click')
    await flushPromises()

    // The author sees the counts without voting, and may still vote.
    expect(wrapper.get('figure').attributes('data-state')).toBe('results')
    expect(wrapper.find(testid('poll-start')).exists()).toBe(true)
  })
})

describe('the Polls API', () => {
  function client(status: number, body: unknown) {
    const fetch = vi.fn(
      async () =>
        new Response(JSON.stringify(body), { status, headers: { 'content-type': 'application/json' } }),
    )
    return { client: createApiClient({ baseUrl: 'http://api.test', fetch }), fetch }
  }

  it('reads a poll, and an unknown one as missing', async () => {
    expect(await loadPoll(client(200, hidden).client, poll.poll)).toEqual({ status: 'found', view: hidden })
    expect(await loadPoll(client(404, {}).client, poll.poll)).toEqual({ status: 'missing' })
  })

  it('casts a vote with PUT, takes it back with DELETE, and reads a refusal', async () => {
    const put = client(200, counted([tea], [1, 0]))
    expect((await votePoll(put.client, poll.poll, [tea])).status).toBe('done')
    expect((put.fetch.mock.calls[0] as unknown as [Request])[0].method).toBe('PUT')

    const del = client(200, hidden)
    expect((await votePoll(del.client, poll.poll, [])).status).toBe('done')
    expect((del.fetch.mock.calls[0] as unknown as [Request])[0].method).toBe('DELETE')

    expect(await votePoll(client(401, {}).client, poll.poll, [tea])).toEqual({ status: 'unauthorized' })
    expect(
      await votePoll(client(400, { detail: 'This poll takes one option.' }).client, poll.poll, [tea]),
    ).toEqual({
      status: 'refused',
      message: 'This poll takes one option.',
    })
  })

  it('gives the shares by option, none while hidden', () => {
    expect(pollShares(hidden)).toEqual({})
    expect(pollShares(counted([], [1, 3]))[coffee]).toEqual({ votes: 3, percent: 75 })
  })
})
