import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import {
  filterProblem,
  groundText,
  hasNote,
  hasReason,
  journalLineText,
  journalObject,
  journalPageSize,
  journalQuery,
  noFilters,
} from '../src/api/journal'
import JournalSection from '../src/components/JournalSection.vue'

// «Журнал» (#177, ADR-0189): the moderators' journal filtered by actor, action, kind and Moscow days, read page by page
// older than the last line, each line in words with its object, reason and actor.
const moderator = '0195f3a0-0000-7000-8000-0000000000a2'
const empty = '00000000-0000-0000-0000-000000000000'

function line(id: number, fields: Record<string, unknown> = {}) {
  return {
    id,
    at: '2026-12-01T09:00:00Z',
    actorAccountId: moderator,
    action: 'applied',
    kind: 'unpublishing',
    postId: '0195f3a0-0000-7000-8000-00000000b001',
    authorAccountId: '0195f3a0-0000-7000-8000-0000000000a1',
    reason: 'spam',
    note: null,
    sanctionId: null,
    until: null,
    topicId: null,
    ...fields,
  }
}

function fakeApi(pages: (query: URLSearchParams) => unknown[]) {
  const queries: URLSearchParams[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const url = new URL(input.url)
      if (url.pathname === '/api/v1/admin/roles/audit') return Response.json([])
      if (url.pathname === '/api/v1/moderation/reasons')
        return Response.json([{ code: 'spam', title: 'Спам и обман' }])
      queries.push(url.searchParams)
      return Response.json(pages(url.searchParams))
    },
  })
  return { api, queries }
}

describe('the filters of the journal', () => {
  it('checks the actor and the period before the API', () => {
    expect(filterProblem(noFilters())).toBeNull()
    expect(filterProblem({ ...noFilters(), actorId: ` ${moderator} ` })).toBeNull()
    expect(filterProblem({ ...noFilters(), actorId: '0195f3a0' })).toMatch(/идентификатор/)
    expect(filterProblem({ ...noFilters(), from: '2026-12-02', to: '2026-12-01' })).toMatch(/раньше/)
    expect(filterProblem({ ...noFilters(), from: '2026-12-01', to: '2026-12-01' })).toBeNull()
  })

  it('asks the API for whole Moscow days and one line more than a page', () => {
    expect(
      journalQuery({ ...noFilters(), action: 'lifted', from: '2026-12-01', to: '2026-12-01' }, 42),
    ).toEqual({
      limit: journalPageSize + 1,
      action: 'lifted',
      from: '2026-11-30T21:00:00.000Z',
      to: '2026-12-01T21:00:00.000Z',
      before: 42,
    })
    expect(journalQuery({ ...noFilters(), actorId: ` ${moderator} `, kind: 'ban_general' })).toEqual({
      limit: journalPageSize + 1,
      actorId: moderator,
      kind: 'ban_general',
    })
  })
})

describe('a line of the journal', () => {
  it('says what was done and to what', () => {
    expect(journalLineText(line(1))).toBe('Снят с публикации · применено')
    expect(journalLineText(line(1, { kind: 'ban_general', action: 'lifted' }))).toBe('Бан · снято')
    expect(journalLineText(line(1, { kind: 'blog_verification', postId: null }))).toBe(
      'Отметка подлинности блога · применено',
    )
    expect(journalLineText(line(1, { kind: 'topic_rename', postId: null }))).toBe('Тема переименована')
    expect(journalLineText(line(1, { kind: 'appeal', action: 'approved' }))).toBe(
      'Обжалование · решение отменено',
    )
    expect(journalLineText(line(1, { kind: 'appeal', action: 'rejected' }))).toBe(
      'Обжалование · решение оставлено в силе',
    )
    expect(
      journalLineText(line(1, { kind: 'antispam_entry', reason: 'stop_word', note: 'казино', postId: null })),
    ).toBe('Стоп-фразы: добавлено «казино»')
    const dictionary = line(1, {
      kind: 'dictionary_entry',
      reason: 'reactions',
      note: 'like: выключена',
      postId: null,
    })
    expect(journalLineText(dictionary)).toBe('Справочник «Реакции» изменён')
    expect(journalLineText({ ...dictionary, reason: 'achievements' })).toBe('Справочник «Ачивки» изменён')
    expect(journalLineText({ ...dictionary, reason: 'topic_stop_words' })).toBe(
      'Справочник «Стоп-лист тем» изменён',
    )
    expect([hasReason(dictionary), hasNote(dictionary), hasReason(line(1))]).toEqual([false, true, true])
    expect(journalObject(line(1))).toBe('пост 0195f3a0')
    // E15-04b, ADR-0225: a sanction of a comment names the comment.
    const hidden = line(1, {
      kind: 'comment_thread_hiding',
      commentId: '0195f3b7-0000-7000-8000-00000000e001',
    })
    expect(journalLineText(hidden)).toBe('Скрытие ветки комментариев · применено')
    expect(journalObject(hidden)).toBe('комментарий 0195f3b7')
    expect(journalObject(line(1, { postId: null, topicId: '0195f3a0-0000-7000-8000-00000000d001' }))).toBe(
      'тема 0195f3a0',
    )
    expect(journalObject(line(1, { postId: null }))).toBe('аккаунт 0195f3a0')
    expect(journalObject(line(1, { postId: null, authorAccountId: empty }))).toBeNull()
  })

  // #179, ADR-0191: a block on a request of an authority shows its ground.
  it('shows the ground of a legal block', () => {
    const blocked = line(1, {
      kind: 'legal_block',
      reason: 'illegal',
      authority: 'Суд',
      document: 'Решение № 2-1',
    })
    expect(journalLineText(blocked)).toBe('Скрытие по требованию закона · применено')
    expect(groundText(blocked)).toBe('Суд · Решение № 2-1')
    expect(groundText(line(1))).toBeNull()
  })
})

describe('JournalSection', () => {
  it('reads the journal page by page and filters it', async () => {
    const { api, queries } = fakeApi((q) =>
      q.get('before')
        ? [line(5)]
        : q.get('action') === 'lifted'
          ? [line(9, { action: 'lifted' })]
          : Array.from({ length: journalPageSize + 1 }, (_, i) => line(100 - i)),
    )
    const wrapper = mount(JournalSection, { props: { api } })
    await flushPromises()

    const items = () => wrapper.find('[data-testid="moderation-journal"]').findAll('li')
    expect(items()).toHaveLength(journalPageSize)
    await wrapper
      .findAll('button')
      .find((b) => b.text() === 'Ещё')!
      .trigger('click')
    await flushPromises()
    expect(queries.at(-1)!.get('before')).toBe(String(100 - journalPageSize + 1))
    expect(items()).toHaveLength(journalPageSize + 1)
    expect(wrapper.findAll('button').some((b) => b.text() === 'Ещё')).toBe(false)

    await wrapper.findAll('select')[0]!.setValue('lifted')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(queries.at(-1)!.get('action')).toBe('lifted')
    expect(items().map((i) => i.find('.journal__what').text())).toEqual(['Снят с публикации · снято'])

    await wrapper.find('.journal__actor').trigger('click')
    await flushPromises()
    expect(queries.at(-1)!.get('actorId')).toBe(moderator)
    expect(queries.at(-1)!.get('action')).toBeNull()
  })

  it('does not ask the API with a wrong actor', async () => {
    const { api, queries } = fakeApi(() => [])
    const wrapper = mount(JournalSection, { props: { api } })
    await flushPromises()
    await wrapper.find('input[type="text"]').setValue('не id')
    await wrapper.find('form').trigger('submit')
    await flushPromises()

    expect(queries).toHaveLength(1)
    expect(wrapper.find('[role="alert"]').text()).toMatch(/идентификатор/)
  })
})
