import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import {
  decisionOfKey,
  duration,
  entryProblem,
  reasonTitle,
  reviewPageSize,
  spamListLine,
} from '../src/api/antispam'
import AntispamSection from '../src/components/AntispamSection.vue'
import ReviewSection from '../src/components/ReviewSection.vue'

// «Проверка» and «Антиспам» (#537, ADR-0175): the queue by pages with its decisions, the held text shown as text only,
// and the lists with their entries and actions, checked roughly before the API.
const author = '0195f3a0-0000-7000-8000-0000000000a1'

function reviewItem(n: number, fields: Record<string, unknown> = {}) {
  return {
    id: `item-${n}`,
    contentKind: 'comment',
    contentId: `content-${n}`,
    postId: 'post-1',
    authorAccountId: author,
    excerpt: `Текст ${n}`,
    reasons: ['insult: дебил*'],
    status: 'pending',
    createdAt: '2026-11-30T08:00:00Z',
    decidedBy: null,
    decidedAt: null,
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

const buttons = (wrapper: ReturnType<typeof mount>, text: string) =>
  wrapper.findAll('button').filter((b) => b.text() === text)

describe('entry checks', () => {
  it('mirror what the API takes into each list', () => {
    expect(entryProblem('stop_word', '  ')).toBe('Введите значение.')
    expect(entryProblem('stop_word', 'ставки на спорт*')).toBeNull()
    expect(entryProblem('stop_word', '!!!')).toMatch(/Слово или фраза/)
    expect(entryProblem('stop_word', 'а'.repeat(201))).toBe('Не длиннее 200 символов.')
    expect(entryProblem('spam_domain', 'https://www.Spam.example/path?q')).toBeNull()
    expect(entryProblem('shortener', 'кц.рф')).toBeNull()
    expect(entryProblem('spam_domain', 'не домен')).toBe('Домен, например spam.example.')
    expect(entryProblem('insult', '*корень*')).toBeNull()
    expect(entryProblem('profanity', 'два слова')).toMatch(/Одно слово/)
    expect(entryProblem('profanity_allow', 'я')).toMatch(/не короче двух/)
  })

  it('name the reasons of the queue in Russian', () => {
    expect(reasonTitle('stop_word: казино')).toBe('Стоп-фраза: казино')
    expect(reasonTitle('premoderation')).toBe('Первые посты нового автора')
    expect(reasonTitle('spam_domain: spam.example')).toBe('Спам-домен: spam.example')
    expect(reasonTitle('duplicate: 3 authors')).toBe('Повтор текста у 3 авторов')
    expect(reasonTitle('something_new: x')).toBe('something_new: x')
  })
})

// E15-23 (ADR-0179): the edits of the lists in the moderators' journal, in words.
describe('spamListLine', () => {
  it('words an entry added or removed and an action set, and leaves other lines alone', () => {
    expect(
      spamListLine({ kind: 'antispam_entry', action: 'applied', reason: 'stop_word', note: 'казино' }),
    ).toBe('Стоп-фразы: добавлено «казино»')
    expect(
      spamListLine({ kind: 'antispam_entry', action: 'lifted', reason: 'spam_domain', note: 'spam.example' }),
    ).toBe('Спам-домены: удалено «spam.example»')
    expect(
      spamListLine({ kind: 'antispam_action', action: 'applied', reason: 'insult', note: 'review' }),
    ).toBe('Оскорбления: действие — на проверку')
    expect(spamListLine({ kind: 'antispam_action', action: 'applied', reason: 'insult', note: 'flag' })).toBe(
      'Оскорбления: действие — помечать',
    )
    expect(spamListLine({ kind: 'review_post', action: 'approved', reason: null })).toBeNull()
  })
})

describe('the moderator’s workplace helpers', () => {
  it('say how long a decision took', () => {
    expect([0, 45, 60, 725, 3600, 3900, 86400, 93600].map(duration)).toEqual([
      '0 с',
      '45 с',
      '1 мин',
      '12 мин',
      '1 ч',
      '1 ч 5 мин',
      '1 дн',
      '1 дн 2 ч',
    ])
  })

  it('read the decision keys by their place, whatever the layout', () => {
    expect(['KeyA', 'KeyH', 'KeyD', 'KeyX'].map(decisionOfKey)).toEqual(['approve', 'hide', 'reject', null])
  })
})

describe('ReviewSection', () => {
  const queue = (path: string) => {
    if (!path.startsWith('/api/v1/moderation/review?')) return undefined
    const page = new URLSearchParams(path.split('?')[1]).get('cursor')
    return page
      ? { status: 200, body: { items: [reviewItem(3)], nextCursor: null } }
      : {
          status: 200,
          body: {
            items: [
              reviewItem(1, { contentKind: 'post', excerpt: '<b>Жирно</b> <script>alert(1)</script>' }),
              reviewItem(2, { authorAccountId: '00000000-0000-0000-0000-000000000000' }),
            ],
            nextCursor: 'next',
          },
        }
  }

  it('reads the queue by pages and shows the held text as text only', async () => {
    const { api, calls } = fakeApi((c) => queue(c.path))
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue', 'accounts.view'] } })
    await flushPromises()
    expect(calls[0]?.path).toBe(`/api/v1/moderation/review?limit=${reviewPageSize}`)
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(2)

    await buttons(wrapper, 'Показать ещё')[0]!.trigger('click')
    await flushPromises()
    expect(calls.map((c) => c.path)).toContain(
      `/api/v1/moderation/review?cursor=next&limit=${reviewPageSize}`,
    )
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(3)
    expect(buttons(wrapper, 'Показать ещё')).toHaveLength(0)

    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')
    const text = wrapper.find('[data-testid="review-text"]')
    expect(text.text()).toBe('<b>Жирно</b> <script>alert(1)</script>')
    expect(text.find('b').exists()).toBe(false)
    expect(text.find('script').exists()).toBe(false)
    expect(wrapper.find('[data-testid="review-item"] a').attributes('href')).toBe(`#users/${author}`)
    expect(wrapper.text()).toContain('Оскорбление: дебил*')
  })

  it('names a guest and hides the card link without accounts.view', async () => {
    const { api } = fakeApi((c) => queue(c.path))
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue'] } })
    await flushPromises()
    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')
    expect(wrapper.find('[data-testid="review-item"] a').exists()).toBe(false)
    expect(wrapper.find('[data-testid="review-item"] code').text()).toBe(author)
    await wrapper.findAll('[data-testid="review-list"] button')[1]!.trigger('click')
    expect(wrapper.find('[data-testid="review-item"]').text()).toContain('Гость')
  })

  it('decides only after the confirmation and takes the item out of the queue', async () => {
    const { api, calls } = fakeApi((c) => queue(c.path))
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue'] } })
    await flushPromises()
    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')

    await buttons(wrapper, 'Удалить')[0]!.trigger('click')
    expect(wrapper.text()).toContain('пост будет удалён как спам')
    await buttons(wrapper, 'Отмена')[0]!.trigger('click')
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(0)

    await buttons(wrapper, 'Удалить')[0]!.trigger('click')
    await buttons(wrapper, 'Да, удалить')[0]!.trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.method === 'POST')).toMatchObject({
      path: '/api/v1/moderation/review/item-1/reject',
    })
    expect(wrapper.find('[role="status"]').text()).toBe('Пост удалён.')
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(1)
    // The next item opens by itself.
    expect(wrapper.find('[data-testid="review-text"]').text()).toBe('Текст 2')

    await buttons(wrapper, 'Скрыть')[0]!.trigger('click')
    expect(wrapper.text()).toContain('комментарий останется скрытым')
    await buttons(wrapper, 'Да, скрыть')[0]!.trigger('click')
    await flushPromises()
    expect(calls.filter((c) => c.method === 'POST').at(-1)?.path).toBe(
      '/api/v1/moderation/review/item-2/hide',
    )
    expect(wrapper.find('[role="status"]').text()).toBe('Комментарий скрыт.')
    expect(wrapper.find('[data-testid="review-item"]').exists()).toBe(false)
  })

  it('shows the whole text and the author’s context from the card, and the pace of the queue', async () => {
    const { api } = fakeApi((c) => {
      if (c.path === '/api/v1/moderation/review/stats') {
        return {
          status: 200,
          body: {
            pending: 2,
            oldestPendingAt: '2026-11-30T08:00:00Z',
            days: 7,
            decided: 5,
            averageDecisionSeconds: 3900,
          },
        }
      }
      if (c.path === '/api/v1/moderation/review/item-1') {
        return {
          status: 200,
          body: {
            item: reviewItem(1, { contentKind: 'post' }),
            text: 'Заголовок\nВесь <i>текст</i> целиком',
            author: {
              id: author,
              createdAt: '2026-01-10T09:00:00Z',
              profile: { blogId: 'blog-1', name: 'Алиса', nickname: 'alice', avatarSources: [] },
              bans: ['messages'],
              history: [{ action: 'applied' }, { action: 'hidden' }],
              decisions: { approved: 1, hidden: 2, rejected: 3 },
            },
          },
        }
      }
      return queue(c.path)
    })
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue'] } })
    await flushPromises()
    expect(wrapper.find('[data-testid="review-stats"]').text()).toMatch(
      /В очереди: 2 · самый старый с .+ · решено за 7 дн\.: 5 · среднее время решения: 1 ч 5 мин/,
    )

    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')
    await flushPromises()
    const card = wrapper.find('[data-testid="review-item"]')
    expect(card.find('[data-testid="review-text"]').text()).toBe('Заголовок\nВесь <i>текст</i> целиком')
    expect(card.find('i').exists()).toBe(false)
    expect(card.find('[data-testid="review-author"]').text()).toBe('Алиса')
    expect(card.find('[data-testid="review-bans"]').text()).toBe('Запрет мессенджера')
    expect(card.find('[data-testid="review-tally"]').text()).toMatch(/одобрено 1, скрыто 2, удалено\s+3/)
    expect(card.find('[data-testid="review-history"]').text()).toMatch(/санкций 1 из последних\s+2 записей/)
  })

  it('moves and decides from the keyboard', async () => {
    const { api, calls } = fakeApi((c) => queue(c.path))
    const wrapper = mount(ReviewSection, {
      props: { api, permissions: ['review.queue'] },
      attachTo: document.body,
    })
    await flushPromises()
    const press = async (code: string, key = code) => {
      window.dispatchEvent(new KeyboardEvent('keydown', { code, key, bubbles: true }))
      await flushPromises()
    }

    await press('KeyA', 'ф')
    expect(wrapper.find('[data-testid="review-item"]').exists()).toBe(false)
    await press('KeyJ', 'о')
    expect(wrapper.find('[data-testid="review-text"]').text()).toBe('<b>Жирно</b> <script>alert(1)</script>')
    await press('ArrowDown')
    expect(wrapper.find('[data-testid="review-text"]').text()).toBe('Текст 2')
    await press('KeyK', 'л')
    expect(wrapper.find('[data-testid="review-text"]').text()).toBe('<b>Жирно</b> <script>alert(1)</script>')

    await press('KeyD', 'в')
    expect(wrapper.text()).toContain('пост будет удалён как спам')
    await press('Escape')
    expect(wrapper.text()).not.toContain('пост будет удалён как спам')
    await press('KeyH', 'р')
    expect(wrapper.text()).toContain('Скрыть: пост станет черновиком автора')
    await press('Enter')
    expect(calls.filter((c) => c.method === 'POST').map((c) => c.path)).toEqual([
      '/api/v1/moderation/review/item-1/hide',
    ])
    expect(wrapper.find('[role="status"]').text()).toBe('Пост скрыт.')

    await press('KeyA', 'ф')
    await press('Enter')
    expect(calls.filter((c) => c.method === 'POST').at(-1)?.path).toBe(
      '/api/v1/moderation/review/item-2/approve',
    )
    expect(wrapper.find('[role="status"]').text()).toBe('Комментарий одобрен и опубликован.')
    await press('Escape')
    wrapper.unmount()
  })

  // E13-09, ADR-0218.
  it('shows a mailing in messages by its text and numbers, and asks only whether it is spam', async () => {
    const mailing = {
      recipients: 5,
      firstSentAt: '2026-12-08T08:00:00Z',
      lastSentAt: '2026-12-08T09:00:00Z',
    }
    const item = reviewItem(1, { contentKind: 'message', held: false, reasons: ['mailing'], mailing })
    const { api, calls } = fakeApi(({ method, path }) =>
      method === 'POST'
        ? undefined
        : /^\/api\/v1\/moderation\/review(\?|$)/.test(path)
          ? { status: 200, body: { items: [item], nextCursor: null } }
          : { status: 404, body: {} },
    )
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue'] } })
    await flushPromises()
    await wrapper.get('[data-testid="review-list"] button').trigger('click')
    await flushPromises()

    const card = wrapper.get('[data-testid="review-item"]')
    expect(card.text()).toContain('Один текст многим людям')
    expect(card.get('[data-testid="review-mailing"]').text()).toMatch(/^5, с .+ по/su)
    expect(card.text()).not.toContain('post-1')
    expect(card.find('[data-testid="review-flagged"]').exists()).toBe(false)
    expect(buttons(wrapper, 'Скрыть')).toHaveLength(0)
    await buttons(wrapper, 'Это спам')[0]!.trigger('click')
    expect(card.text()).toContain('отправленные сообщения останутся')
    await buttons(wrapper, 'Да, это спам')[0]!.trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'POST' && c.path.endsWith('/item-1/reject'))).toBe(true)
    expect(wrapper.get('[role="status"]').text()).toBe('Рассылка: это спам.')
  })

  it('takes out an item another moderator decided and keeps one on a failure', async () => {
    let status = 409
    const { api } = fakeApi((c) =>
      c.method === 'POST'
        ? { status, body: { status, code: status === 409 ? 'moderation.review_decided' : undefined } }
        : queue(c.path),
    )
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue'] } })
    await flushPromises()
    await wrapper.findAll('[data-testid="review-list"] button')[1]!.trigger('click')
    await buttons(wrapper, 'Одобрить')[0]!.trigger('click')
    await buttons(wrapper, 'Да, одобрить')[0]!.trigger('click')
    await flushPromises()
    expect(wrapper.find('[role="status"]').text()).toBe('Этот элемент уже проверил другой модератор.')
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(1)

    status = 500
    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')
    await buttons(wrapper, 'Одобрить')[0]!.trigger('click')
    await buttons(wrapper, 'Да, одобрить')[0]!.trigger('click')
    await flushPromises()
    expect(wrapper.find('[role="status"]').text()).toBe('Решение не сохранилось. Попробуйте ещё раз.')
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(1)
  })

  // #620, ADR-0274: what the queue hid is listed apart; a comment comes back from there, a post from its sanctions.
  it('returns a hidden comment after the confirmation and points a hidden post to its sanctions', async () => {
    let status = 204
    const { api, calls } = fakeApi((c) => {
      if (c.method === 'POST') {
        return status === 204 ? undefined : { status, body: { status, code: 'moderation.review_decided' } }
      }
      if (c.path.startsWith('/api/v1/moderation/review?') && c.path.includes('status=hidden')) {
        const hidden = { status: 'hidden', decidedAt: '2026-12-01T08:00:00Z' }
        return {
          status: 200,
          body: {
            items: [
              reviewItem(1, hidden),
              reviewItem(2, hidden),
              reviewItem(3, { ...hidden, contentKind: 'post' }),
            ],
            nextCursor: null,
          },
        }
      }
      return queue(c.path)
    })
    const wrapper = mount(ReviewSection, { props: { api, permissions: ['review.queue'] } })
    await flushPromises()
    await wrapper.find('[data-testid="review-hidden"]').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-testid="review-hidden"]').attributes('aria-pressed')).toBe('true')
    expect(wrapper.find('[data-testid="review-keys"]').exists()).toBe(false)
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(3)

    await wrapper.findAll('[data-testid="review-list"] button')[2]!.trigger('click')
    expect(wrapper.find('[data-testid="review-hidden-post"]').exists()).toBe(true)
    expect(buttons(wrapper, 'Вернуть')).toHaveLength(0)

    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')
    expect(wrapper.find('#review-title').text()).toBe('Комментарий скрыт')
    expect(buttons(wrapper, 'Одобрить')).toHaveLength(0)
    await buttons(wrapper, 'Вернуть')[0]!.trigger('click')
    expect(wrapper.text()).toContain('автор получит уведомление')
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(0)
    await buttons(wrapper, 'Да, вернуть')[0]!.trigger('click')
    await flushPromises()
    expect(calls.find((c) => c.method === 'POST')?.path).toBe('/api/v1/moderation/review/item-1/restore')
    expect(wrapper.find('[role="status"]').text()).toBe('Комментарий возвращён.')
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(2)

    status = 409
    await wrapper.findAll('[data-testid="review-list"] button')[0]!.trigger('click')
    await buttons(wrapper, 'Вернуть')[0]!.trigger('click')
    await buttons(wrapper, 'Да, вернуть')[0]!.trigger('click')
    await flushPromises()
    expect(wrapper.find('[role="status"]').text()).toBe('Этот комментарий уже вернул другой модератор.')
    expect(wrapper.findAll('[data-testid="review-list"] li')).toHaveLength(1)
  })

  it('says when the queue is empty or did not load', async () => {
    const empty = mount(ReviewSection, {
      props: {
        api: fakeApi(() => ({ status: 200, body: { items: [], nextCursor: null } })).api,
        permissions: [],
      },
    })
    expect(empty.text()).toContain('Загружаем…')
    await flushPromises()
    expect(empty.text()).toContain('Очередь пуста.')
    const refused = mount(ReviewSection, {
      props: { api: fakeApi(() => ({ status: 403, body: { status: 403 } })).api, permissions: [] },
    })
    await flushPromises()
    expect(refused.find('[role="alert"]').text()).toBe('Нет права проверять очередь.')
  })
})

describe('AntispamSection', () => {
  const lists = () => [
    {
      list: 'stop_word',
      action: 'review',
      entries: [
        {
          id: 'e1',
          list: 'stop_word',
          value: 'Kазино',
          normalized: 'казино',
          addedBy: author,
          addedAt: '2026-11-29T10:00:00Z',
        },
      ],
      builtIn: [],
    },
    { list: 'spam_domain', action: 'reject', entries: [], builtIn: [] },
    { list: 'shortener', action: 'review', entries: [], builtIn: ['bit.ly'] },
    { list: 'profanity', action: 'reject', entries: [], builtIn: ['х*й'] },
    { list: 'insult', action: 'review', entries: [], builtIn: [] },
    { list: 'profanity_allow', action: null, entries: [], builtIn: [] },
  ]

  function section(answer: (call: Call) => Answer = () => undefined) {
    const fake = fakeApi((c) =>
      c.method === 'GET' ? { status: 200, body: lists() } : (answer(c) ?? { status: 204 }),
    )
    return { ...fake, wrapper: mount(AntispamSection, { props: { api: fake.api } }) }
  }

  const tab = (wrapper: ReturnType<typeof mount>, name: string) =>
    wrapper.findAll('[role="tab"]').find((t) => t.text() === name)!

  it('warns that the lists are moderation data and tabs every list', async () => {
    const { wrapper } = section()
    await flushPromises()
    expect(wrapper.find('[role="note"]').text()).toContain('служебные данные модерации')
    expect(wrapper.findAll('[role="tab"]').map((t) => t.text())).toEqual([
      'Стоп-фразы',
      'Спам-домены',
      'Сокращатели',
      'Мат',
      'Оскорбления',
      'Исключения',
    ])
    expect(wrapper.find('[data-testid="entries"]').text()).toContain('ищем как «казино»')
    await tab(wrapper, 'Мат').trigger('click')
    expect(wrapper.find('[data-testid="built-in"]').text()).toBe('х*й')
    await tab(wrapper, 'Исключения').trigger('click')
    expect(wrapper.findAll('input[type="radio"]')).toHaveLength(0)
  })

  it('checks a value before sending it and shows what the API refused', async () => {
    const { wrapper, calls } = section((c) =>
      c.body.includes('casino.example')
        ? { status: 409, body: { status: 409, code: 'moderation.spam_entry_exists' } }
        : { status: 400, body: { status: 400, errors: { value: ['Домен, например spam.example.'] } } },
    )
    await flushPromises()
    await tab(wrapper, 'Спам-домены').trigger('click')
    await wrapper.find('input[type="text"]').setValue('не домен')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('.antispam__hint').text()).toBe('Домен, например spam.example.')
    expect(wrapper.find('input[type="text"]').attributes('aria-invalid')).toBe('true')
    expect(calls.filter((c) => c.method === 'POST')).toHaveLength(0)

    await wrapper.find('input[type="text"]').setValue('casino.example')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.at(-1)).toMatchObject({
      method: 'POST',
      path: '/api/v1/moderation/antispam/spam_domain/entries',
      body: '{"value":"casino.example"}',
    })
    expect(wrapper.find('[role="alert"]').text()).toBe('Это значение уже в списке.')
  })

  it('adds an entry, removes one after the confirmation and sets the action', async () => {
    const { wrapper, calls } = section((c) =>
      c.method === 'POST'
        ? {
            status: 201,
            body: {
              id: 'e2',
              list: 'stop_word',
              value: 'ставки',
              normalized: 'ставки',
              addedBy: author,
              addedAt: '2026-11-30T09:00:00Z',
            },
          }
        : undefined,
    )
    await flushPromises()
    await wrapper.find('input[type="text"]').setValue('  ставки ')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.at(-1)?.body).toBe('{"value":"ставки"}')
    expect(wrapper.find('[role="status"]').text()).toBe('«ставки» добавлено.')
    expect(wrapper.findAll('[data-testid="entries"] li')).toHaveLength(2)

    await wrapper.find('[aria-label="Удалить «Kазино»"]').trigger('click')
    expect(calls.filter((c) => c.method === 'DELETE')).toHaveLength(0)
    await wrapper.find('[aria-label="Да, удалить «Kазино»"]').trigger('click')
    await flushPromises()
    expect(calls.at(-1)).toMatchObject({
      method: 'DELETE',
      path: '/api/v1/moderation/antispam/stop_word/entries/e1',
    })
    expect(wrapper.findAll('[data-testid="entries"] li')).toHaveLength(1)

    await wrapper.find('input[value="reject"]').setValue(true)
    await flushPromises()
    expect(calls.at(-1)).toMatchObject({
      method: 'PUT',
      path: '/api/v1/moderation/antispam/settings/stop_word',
      body: '{"action":"reject"}',
    })
    expect(wrapper.find('[role="status"]').text()).toBe('Совпадения теперь отклоняются.')
  })

  it('tells a moderator without the right that the lists are an admin’s', async () => {
    const wrapper = mount(AntispamSection, {
      props: { api: fakeApi(() => ({ status: 403, body: { status: 403 } })).api },
    })
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Списки антиспама ведёт только администратор.')
    expect(wrapper.find('[role="tablist"]').exists()).toBe(false)
  })
})
