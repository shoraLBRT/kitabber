import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import { blockProblems, emptyForm, postIdOf } from '../src/api/legal-blocks'
import LegalBlocksSection from '../src/components/LegalBlocksSection.vue'

// «Требования закона» (#179, ADR-0191): an admin blocks a post by its link or id with the ground of the request, sees
// the blocks that hold and lifts one; a form without the ground is caught before the API.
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

const postId = '0195f3a0-0000-7000-8000-00000000b001'
const blockOf = (id: string) => ({
  id: '0195f3a0-0000-7000-8000-00000000c001',
  postId: id,
  kind: 'legal_block',
  reason: 'illegal',
  note: null,
  appliedBy: '0195f3a0-0000-7000-8000-0000000000a3',
  appliedAt: '2026-12-04T09:15:00Z',
  fromBlogId: null,
  authority: 'Роскомнадзор',
  document: 'Требование № 1',
})

describe('the form of a legal block', () => {
  it('takes a post by its id or its link on the site', () => {
    expect(postIdOf(postId)).toBe(postId)
    expect(postIdOf(`https://site.test/u/anna/${postId}-zagolovok?x=1#c`)).toBe(postId)
    expect(postIdOf(`/cats/${postId.toUpperCase()}/`)).toBe(postId)
    expect(postIdOf('https://site.test/u/anna')).toBeNull()
  })

  it('needs the post, who asked and the document', () => {
    expect(Object.keys(blockProblems(emptyForm()))).toEqual(['post', 'authority', 'document'])
    expect(blockProblems({ post: postId, authority: 'Суд', document: '№ 2-1', note: '' })).toEqual({})
    expect(
      Object.keys(
        blockProblems({
          post: postId,
          authority: 'а'.repeat(201),
          document: 'б'.repeat(501),
          note: 'в'.repeat(1001),
        }),
      ),
    ).toEqual(['authority', 'document', 'note'])
  })
})

describe('LegalBlocksSection', () => {
  it('blocks a post with its ground and lifts the block', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.path === '/api/v1/moderation/legal-blocks') return { status: 200, body: [] }
      if (call.method === 'POST') return { status: 201, body: blockOf(postId) }
      return undefined
    })
    const wrapper = mount(LegalBlocksSection, { props: { api } })
    await flushPromises()
    expect(wrapper.text()).toContain('Скрытых постов нет.')

    const inputs = wrapper.findAll('input')
    await inputs[0]!.setValue(`https://site.test/u/anna/${postId}-post`)
    await inputs[1]!.setValue(' Роскомнадзор ')
    await inputs[2]!.setValue('Требование № 1')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const put = calls.find((c) => c.method === 'POST')!
    expect(put.path).toBe(`/api/v1/moderation/posts/${postId}/legal-block`)
    expect(JSON.parse(put.body)).toEqual({
      authority: 'Роскомнадзор',
      document: 'Требование № 1',
      note: null,
    })
    expect(wrapper.get('[data-testid="legal-blocks"]').text()).toContain('Роскомнадзор · Требование № 1')
    expect(wrapper.get('[role="status"]').text()).toContain('основание записано в журнал')

    await wrapper.get('[data-testid="legal-blocks"] button').trigger('click')
    await flushPromises()
    expect(calls.at(-1)).toMatchObject({
      method: 'DELETE',
      path: `/api/v1/moderation/posts/${postId}/legal-block`,
    })
    expect(wrapper.text()).toContain('Скрытых постов нет.')
  })

  it('catches a form without the ground and says why the API refused', async () => {
    const { api, calls } = fakeApi((call) => {
      if (call.path === '/api/v1/moderation/legal-blocks') return { status: 200, body: [] }
      return { status: 409, body: { code: 'moderation.already_applied' } }
    })
    const wrapper = mount(LegalBlocksSection, { props: { api } })
    await flushPromises()
    await wrapper.findAll('input')[0]!.setValue(postId)
    await wrapper.get('form').trigger('submit')
    expect(wrapper.text()).toContain('Укажите, кто требует.')
    expect(calls.filter((c) => c.method === 'POST')).toEqual([])

    await wrapper.findAll('input')[1]!.setValue('Суд')
    await wrapper.findAll('input')[2]!.setValue('Решение № 2-1')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toBe('Пост уже скрыт по требованию.')
  })
})
