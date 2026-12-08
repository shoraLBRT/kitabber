import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import AppealList from '../../components/appeals/AppealList.vue'
import {
  appealInputOf,
  appealProblem,
  type Appealable,
  type AppealsApi,
  type AppealsOutcome,
} from '../../api/appeals'
import { isAppealable } from '../../api/notifications'

// The appeal of a moderator's decision (E15-21, FR-MOD, ADR-0192): the author's list of the sanctions and bans that hold
// with its states (loading, empty, error), the form that appeals once, the appeal waiting and decided; and which
// notifications offer «Обжаловать». The page against the fake API is in e2e/appeals.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const sanctionId = '0195f3a0-0000-7000-8000-0000000000a1'
const banId = '0195f3a0-0000-7000-8000-0000000000a2'
const post = '0195f3a0-0000-7000-8000-0000000000c1'

const sanction: Appealable = {
  subject: 'sanction',
  subjectId: sanctionId,
  kind: 'unpublishing',
  postId: post,
  reason: 'spam',
  reasonTitle: 'Спам и обман',
  rule: '4',
  note: 'Реклама',
  until: null,
  appliedAt: '2026-12-01T10:00:00Z',
  appeal: null,
}

const ban: Appealable = {
  ...sanction,
  subject: 'ban',
  subjectId: banId,
  kind: 'messages',
  postId: null,
  reason: 'abuse',
  reasonTitle: 'Оскорбления и травля',
  rule: '2',
  note: null,
  appeal: {
    id: '0195f3a0-0000-7000-8000-0000000000d1',
    subject: 'ban',
    subjectId: banId,
    kind: 'messages',
    postId: null,
    reason: 'abuse',
    authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
    text: 'Я не оскорблял',
    filedAt: '2026-12-02T10:00:00Z',
    outcome: 'upheld',
    answer: 'Оскорбления в трёх сообщениях',
    decidedAt: '2026-12-03T10:00:00Z',
    note: null,
    until: null,
  },
}

function fakeApi(overrides: Partial<AppealsApi> = {}): AppealsApi {
  return {
    load: vi.fn(async () => ({ status: 200, body: structuredClone([sanction, ban]) })),
    file: vi.fn(async (input) => ({
      status: 201,
      body: {
        ...ban.appeal,
        subject: input.subject,
        subjectId: input.subjectId,
        outcome: null,
        answer: null,
      },
    })),
    ...overrides,
  }
}

let wrapper: VueWrapper | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  vi.restoreAllMocks()
})

async function mountList(api: AppealsApi) {
  wrapper = mount(AppealList, { props: { api }, global: { stubs } })
  await flushPromises()
  return wrapper
}

describe('AppealList', () => {
  it('shows a skeleton until the list is read', async () => {
    let answer: (value: AppealsOutcome) => void = () => {}
    const api = fakeApi({ load: vi.fn(() => new Promise<AppealsOutcome>((resolve) => (answer = resolve))) })
    wrapper = mount(AppealList, { props: { api }, global: { stubs } })
    await flushPromises()
    expect(wrapper.find('[data-testid="appeals-loading"]').exists()).toBe(true)

    answer({ status: 200, body: [] })
    await flushPromises()
    expect(wrapper.find('[data-testid="appeals-loading"]').exists()).toBe(false)
    expect(wrapper.text()).toContain('Действующих решений модераторов нет.')
  })

  it('says the list failed and reads it again on «Повторить»', async () => {
    const load = vi
      .fn<AppealsApi['load']>()
      .mockResolvedValueOnce({ status: 500 })
      .mockResolvedValueOnce({ status: 200, body: [sanction] })
    const view = await mountList(fakeApi({ load }))
    expect(view.find('[role="alert"]').text()).toContain('Не удалось загрузить решения.')

    await view
      .findAll('button')
      .find((b) => b.text() === 'Повторить')!
      .trigger('click')
    await flushPromises()
    expect(view.findAll('[data-testid="appealable"]')).toHaveLength(1)
  })

  it('shows each decision with its reason, and an upheld appeal with the answer', async () => {
    const view = await mountList(fakeApi())
    const [first, second] = view.findAll('[data-testid="appealable"]')
    expect(first!.text()).toContain('Пост снят с публикации')
    expect(first!.text()).toContain('Причина: Спам и обман (пункт 4 правил). Реклама')
    expect(first!.find('a').attributes('href')).toBe(`/u/-/${post}`)
    expect(first!.find('[data-testid="appeal-file"]').exists()).toBe(true)
    expect(second!.text()).toContain('Сообщения закрыты навсегда')
    expect(second!.find('[data-testid="appeal-file"]').exists()).toBe(false)
    expect(second!.find('[data-testid="appeal-upheld"]').text().replace(/\s+/g, ' ')).toBe(
      'Обжалование рассмотрено: решение оставлено в силе. Ответ: Оскорбления в трёх сообщениях',
    )
  })

  it('appeals once with the words, and then says the appeal waits', async () => {
    const api = fakeApi()
    const view = await mountList(api)
    const item = view.findAll('[data-testid="appealable"]')[0]!

    await item.find('[data-testid="appeal-file"]').trigger('click')
    await flushPromises()
    expect(item.text()).toContain('Напишите, почему решение неверно.')
    expect(api.file).not.toHaveBeenCalled()

    await item.find('textarea').setValue('  Это обзор, а не реклама  ')
    await item.find('[data-testid="appeal-file"]').trigger('click')
    await flushPromises()
    expect(api.file).toHaveBeenCalledWith({
      subject: 'sanction',
      subjectId: sanctionId,
      text: 'Это обзор, а не реклама',
    })
    expect(item.find('[data-testid="appeal-file"]').exists()).toBe(false)
    expect(item.find('[data-testid="appeal-pending"]').text()).toContain('рассматривает другой модератор')
  })

  it('says the appeal failed and keeps the form', async () => {
    const view = await mountList(fakeApi({ file: vi.fn(async () => ({ status: 500 })) }))
    const item = view.findAll('[data-testid="appealable"]')[0]!
    await item.find('textarea').setValue('Обзор')
    await item.find('[data-testid="appeal-file"]').trigger('click')
    await flushPromises()
    expect(item.text()).toContain('Не удалось отправить обжалование.')
    expect(item.find('[data-testid="appeal-file"]').exists()).toBe(true)
  })
})

describe('appeals', () => {
  it('checks the words and the input the site passes on', () => {
    expect(appealProblem('   ')).toBe('missing')
    expect(appealProblem('x'.repeat(1001))).toBe('long')
    expect(appealProblem('Обзор')).toBeNull()
    expect(appealInputOf({ subject: 'ban', subjectId: banId, text: 'x' })).toEqual({
      subject: 'ban',
      subjectId: banId,
      text: 'x',
    })
    expect(appealInputOf({ subject: 'warning', subjectId: banId, text: 'x' })).toBeNull()
    expect(appealInputOf({ subject: 'ban', subjectId: 'nope', text: 'x' })).toBeNull()
  })

  it('offers «Обжаловать» on a sanction and a ban, but not on a legal block or a purge', () => {
    expect(isAppealable({ type: 'account_restricted' })).toBe(true)
    const of = (sanction: string) =>
      isAppealable({ type: 'moderation_sanction', moderation: { sanction, reason: 'x', note: null } })
    expect(of('unpublishing')).toBe(true)
    expect(of('legal_block')).toBe(false)
    expect(of('purge')).toBe(false)
    expect(isAppealable({ type: 'moderation_sanction_lifted' })).toBe(false)
  })
})

describe('AppealList: a decision on a comment', () => {
  it('names it and shows the text of the comment (E15-04b, ADR-0225)', async () => {
    const hidden = {
      ...sanction,
      kind: 'comment_thread_hiding',
      commentId: banId,
      commentText: 'Купите здесь',
    }
    const load = async () => ({ status: 200, body: [hidden] }) as AppealsOutcome
    const list = mount(AppealList, { props: { api: { load, file: vi.fn() } }, global: { stubs } })
    await flushPromises()
    expect(list.text()).toContain('Комментарий скрыт вместе с ответами')
    expect(list.get('[data-testid="appeal-comment"]').text()).toBe('Комментарий: «Купите здесь»')
    list.unmount()
  })
})
