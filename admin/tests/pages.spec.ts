import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { pageProblems } from '../src/api/pages'
import PagesSection from '../src/components/PagesSection.vue'

// «Страницы» (#169, ADR-0178): an admin picks a static page, saves a new text as the next revision, takes an earlier
// revision back into the form, and is told when another admin saved first.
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

const admin = '0195f3a0-0000-7000-8000-0000000000a1'
const summaries = (rulesRevision: number) => [
  { slug: 'about', title: 'О проекте', revision: 0, updatedAt: null, updatedBy: null },
  {
    slug: 'rules',
    title: 'Правила',
    revision: rulesRevision,
    updatedAt: '2026-11-30T10:00:00Z',
    updatedBy: admin,
  },
]
const rules = (revision: number, body = 'Новый текст') => ({
  slug: 'rules',
  title: 'Правила',
  body,
  revision,
  updatedAt: '2026-11-30T10:00:00Z',
  placeholder: false,
})
const revision = (number: number, body: string) => ({
  number,
  title: 'Правила',
  body,
  editedAt: '2026-11-30T10:00:00Z',
  editedBy: admin,
})

describe('page checks', () => {
  it('mirror what the API takes for a title and a text', () => {
    expect(pageProblems('Правила', 'Текст')).toEqual({})
    expect(Object.keys(pageProblems(' ', 'Текст'))).toEqual(['title'])
    expect(Object.keys(pageProblems('Т'.repeat(121), ' '))).toEqual(['title', 'body'])
    expect(Object.keys(pageProblems('Т', 'т'.repeat(50_001)))).toEqual(['body'])
  })
})

describe('PagesSection', () => {
  it('lists the pages, opens one with its history and saves a new revision from the current one', async () => {
    let saved = 1
    const { api, calls } = fakeApi((call) => {
      if (call.path === '/api/v1/admin/pages') return { status: 200, body: summaries(saved) }
      if (call.path === '/api/v1/pages/rules')
        return { status: 200, body: rules(saved, saved === 1 ? 'Старый' : 'Новый текст') }
      if (call.path === '/api/v1/admin/pages/rules/revisions')
        return {
          status: 200,
          body: saved === 1 ? [revision(1, 'Старый')] : [revision(2, 'Новый текст'), revision(1, 'Старый')],
        }
      if (call.method === 'PUT') {
        saved = 2
        return { status: 200, body: rules(2) }
      }
      return undefined
    })
    const wrapper = mount(PagesSection, { props: { api } })
    await flushPromises()

    expect(wrapper.text()).toContain('текст не сохранён')
    await wrapper.get('[data-slug="rules"]').trigger('click')
    await flushPromises()
    expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('Старый')
    expect(wrapper.findAll('[data-testid="page-history"] li')).toHaveLength(1)

    await wrapper.get('textarea').setValue('Новый текст')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const put = calls.find((c) => c.method === 'PUT')!
    expect(put.path).toBe('/api/v1/admin/pages/rules')
    expect(JSON.parse(put.body)).toEqual({ title: 'Правила', body: 'Новый текст', revision: 1 })
    expect(wrapper.get('[role="status"]').text()).toContain('правка №2')
    expect(wrapper.findAll('[data-testid="page-history"] li')).toHaveLength(2)
  })

  it('takes an earlier revision into the form, refuses an empty text and says when another admin saved first', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.path === '/api/v1/admin/pages') return { status: 200, body: summaries(2) }
      if (call.path === '/api/v1/pages/rules') return { status: 200, body: rules(2) }
      if (call.path === '/api/v1/admin/pages/rules/revisions')
        return { status: 200, body: [revision(2, 'Новый текст'), revision(1, 'Старый')] }
      if (call.method === 'PUT') return { status: 409, body: { code: 'pages.revision_conflict' } }
      return undefined
    })
    const wrapper = mount(PagesSection, { props: { api } })
    await flushPromises()
    await wrapper.get('[data-slug="rules"]').trigger('click')
    await flushPromises()

    await wrapper.findAll('[data-testid="page-history"] li')[1]!.get('button').trigger('click')
    expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('Старый')

    await wrapper.get('textarea').setValue('  ')
    await wrapper.get('form').trigger('submit')
    expect(wrapper.text()).toContain('Текст — от 1 до 50000 символов.')
    expect(calls.some((c) => c.method === 'PUT')).toBe(false)

    await wrapper.get('textarea').setValue('Старый')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toContain('уже изменил кто-то другой')
  })

  it('shows the placeholder of a page without a text and an empty form', async () => {
    const { api } = fakeApi((call) => {
      if (call.path === '/api/v1/admin/pages') return { status: 200, body: summaries(1) }
      if (call.path === '/api/v1/pages/about')
        return {
          status: 200,
          body: {
            slug: 'about',
            title: 'О проекте',
            body: 'Текст готовится.',
            revision: 0,
            updatedAt: null,
            placeholder: true,
          },
        }
      if (call.path === '/api/v1/admin/pages/about/revisions') return { status: 200, body: [] }
      return undefined
    })
    const wrapper = mount(PagesSection, { props: { api } })
    await flushPromises()
    await wrapper.get('[data-slug="about"]').trigger('click')
    await flushPromises()

    expect(wrapper.text()).toContain('сайт показывает заглушку')
    expect((wrapper.get('textarea').element as HTMLTextAreaElement).value).toBe('')
    expect(wrapper.text()).toContain('Правок пока нет.')
  })

  it('tells an account without the right that only an admin keeps the pages', async () => {
    const { api } = fakeApi(() => ({ status: 403, body: { code: 'forbidden' } }))
    const wrapper = mount(PagesSection, { props: { api } })
    await flushPromises()

    expect(wrapper.get('[role="alert"]').text()).toBe('Страницы ведёт только администратор.')
  })
})
