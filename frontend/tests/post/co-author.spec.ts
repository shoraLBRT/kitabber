import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../../api/client'
import {
  coAuthorProblem,
  nicknameOf,
  ownCoAuthor,
  withoutCoAuthor,
  type CoAuthorApi,
} from '../../api/co-author'
import { loadPostForEdit } from '../../api/post-edit'
import { lookUpPost, type Post } from '../../api/posts'
import type { FeedBlog } from '../../api/feeds'
import CoAuthorDialog from '../../components/post/CoAuthorDialog.vue'
import CoAuthorInvitation from '../../components/post/CoAuthorInvitation.vue'
import { useToast } from '../../composables/useToast'
import { noPostMenuFeatures, postMenuItems } from '../../utils/post-menu'

// The co-author of a post (E07-13, FR-POST, ADR-0232): the dialog of the author and of the co-author, the invitation above
// the post, the words of a refusal, and who the site takes for the co-author. The rights themselves are checked by the
// backend (CoAuthorApiTests); the whole way in both profiles is in e2e/co-author.spec.ts.
const annaAccount = '0195f3a0-0000-7000-8000-000000000001'
const borisAccount = '0195f3a0-0000-7000-8000-000000000002'
const boris: FeedBlog = {
  id: '0195f3a0-0000-7000-8000-0000000000b2',
  type: 'personal',
  name: 'Борис',
  nickname: 'boris',
  avatarSources: [],
  verified: false,
}
const post = {
  id: '0195f3a0-0000-7000-8000-0000000000c1',
  blogId: '0195f3a0-0000-7000-8000-0000000000b1',
  authorAccountId: annaAccount,
  title: 'Коты',
  slug: 'koty',
  body: { version: 1, blocks: [] },
  status: 'published',
  revision: 4,
  comments: 'everyone',
  mentions: {},
} as unknown as Post
const coAuthored: Post = { ...post, coAuthorAccountId: borisAccount, coAuthor: boris }
const invited = (forReader: boolean): Post => ({ ...post, coAuthorInvitation: { forReader, person: boris } })

const api = (status: number, body?: unknown) => {
  const answer = async () => ({ status, body })
  return {
    invite: vi.fn<CoAuthorApi['invite']>(answer),
    accept: vi.fn<CoAuthorApi['accept']>(answer),
    remove: vi.fn<CoAuthorApi['remove']>(answer),
  }
}

let wrapper: VueWrapper | undefined
beforeEach(() => {
  useToast().clear()
  document.body.innerHTML = '<div id="teleports"></div>'
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

const el = (testid: string) => document.querySelector<HTMLElement>(`[data-testid="${testid}"]`)
const toasts = () => useToast().toasts.map((toast) => toast.message)

async function openDialog(shown: Post, calls: CoAuthorApi, own = true) {
  wrapper = mount(CoAuthorDialog, {
    props: { post: shown, own, api: calls, open: false },
    attachTo: document.body,
  })
  await wrapper.setProps({ open: true })
  await flushPromises()
}
async function submit() {
  el('co-author-dialog')!.dispatchEvent(new Event('submit', { cancelable: true }))
  await flushPromises()
}
async function type(nickname: string) {
  const field = el('co-author-nickname') as HTMLInputElement
  field.value = nickname
  field.dispatchEvent(new Event('input'))
  await flushPromises()
}

describe('CoAuthorDialog', () => {
  it('invites the person by nickname, closes and passes the post up', async () => {
    const calls = api(200, invited(false))
    await openDialog(post, calls)
    expect(document.activeElement).toBe(el('co-author-nickname'))
    await type(' @boris ')
    await submit()
    expect(calls.invite).toHaveBeenCalledWith(post.id, 'boris')
    expect(wrapper!.emitted('update:open')?.at(-1)).toEqual([false])
    expect(wrapper!.emitted('changed')).toEqual([[invited(false)]])
    expect(toasts()).toEqual(['Приглашение отправлено'])
  })

  it('asks for the nickname before sending', async () => {
    const calls = api(200)
    await openDialog(post, calls)
    await submit()
    expect(calls.invite).not.toHaveBeenCalled()
    expect(el('co-author-nickname')!.getAttribute('aria-invalid')).toBe('true')
    expect(document.body.textContent).toContain('Введите никнейм')
  })

  it('shows the refusal beside the field and a failure as an alert, and stays open', async () => {
    const calls = api(400, { errors: { nickname: ['Человека с таким адресом нет.'] } })
    await openDialog(post, calls)
    await type('nobody')
    await submit()
    expect(el('co-author-nickname')!.getAttribute('aria-invalid')).toBe('true')
    expect(document.body.textContent).toContain('Человека с таким адресом нет.')

    calls.invite.mockResolvedValue({ status: 502 })
    await submit()
    expect(el('co-author-nickname')!.getAttribute('aria-invalid')).toBeNull()
    expect(el('co-author-error')!.textContent).toBe('Не получилось. Попробуйте ещё раз.')
    expect(wrapper!.emitted('changed')).toBeUndefined()
  })

  it.each([
    [
      'the author withdraws the invitation',
      invited(false),
      true,
      'Отозвать приглашение',
      'Приглашение отозвано',
    ],
    ['the author removes the co-author', coAuthored, true, 'Убрать соавтора', 'Соавтор убран'],
    ['the co-author leaves', coAuthored, false, 'Выйти из соавторов', 'Вы больше не соавтор'],
  ])('%s', async (_, shown, own, button, done) => {
    const calls = api(204)
    await openDialog(shown, calls, own)
    expect(el('co-author-nickname')).toBeNull()
    expect(el('co-author-confirm')!.textContent).toContain(button)
    if (own) expect(el('co-author-dialog')!.textContent).toContain('Борис')
    await submit()
    expect(calls.remove).toHaveBeenCalledWith(post.id)
    expect(wrapper!.emitted('changed')).toEqual([[withoutCoAuthor(shown)]])
    expect(toasts()).toEqual([done])
  })
})

describe('CoAuthorInvitation', () => {
  const mountInvitation = (calls: CoAuthorApi) =>
    (wrapper = mount(CoAuthorInvitation, { props: { post: invited(true), author: 'Анна', api: calls } }))

  it('accepts and passes the post up with its co-author', async () => {
    const calls = api(200, coAuthored)
    const banner = mountInvitation(calls)
    expect(banner.text()).toContain('Анна приглашает вас в соавторы')
    await banner.get('[data-testid="co-author-accept"]').trigger('click')
    await flushPromises()
    expect(calls.accept).toHaveBeenCalledWith(post.id)
    expect(banner.emitted('changed')).toEqual([[coAuthored]])
  })

  it('declines, and the post keeps no trace of the invitation', async () => {
    const calls = api(204)
    const banner = mountInvitation(calls)
    await banner.get('[data-testid="co-author-decline"]').trigger('click')
    await flushPromises()
    expect(calls.remove).toHaveBeenCalledWith(post.id)
    expect((banner.emitted('changed')![0]![0] as Post).coAuthorInvitation).toBeNull()
  })

  it('says why it could not accept and keeps the buttons', async () => {
    const banner = mountInvitation(api(404, { code: 'posts.co_author_invitation_not_found' }))
    await banner.get('[data-testid="co-author-accept"]').trigger('click')
    await flushPromises()
    expect(banner.get('[role="alert"]').text()).toBe('Приглашения уже нет. Обновите страницу.')
    expect(banner.emitted('changed')).toBeUndefined()
  })
})

describe('the words of a refusal', () => {
  it.each([
    [401, undefined, 'Сессия'],
    [403, 'email_not_confirmed', 'подтвердите почту'],
    [403, 'posts.co_author_unavailable', 'нельзя сделать соавтором'],
    [409, 'posts.co_author_taken', 'уже есть соавтор'],
    [409, 'posts.under_review', 'на проверке'],
    [429, 'rate_limited', 'Слишком много приглашений'],
    [0, undefined, 'Не получилось'],
  ])('%i %s', (status, code, text) => {
    expect(coAuthorProblem({ status, body: code ? { code } : undefined }).text).toContain(text)
  })

  it('takes «@boris» for «boris»', () => {
    expect(nicknameOf(' @boris ')).toBe('boris')
  })
})

describe('who the co-author is', () => {
  const client = (shown: Post) =>
    createApiClient({
      baseUrl: 'http://api.test',
      fetch: async (request: Request) =>
        Response.json(
          request.url.includes('/profiles/')
            ? { id: post.blogId, nickname: 'anna', type: 'personal' }
            : shown,
        ),
    })

  it('is decided by the reader’s account, and an invitation is not enough', async () => {
    expect(await lookUpPost(client(coAuthored), post.id, borisAccount.toUpperCase())).toMatchObject({
      own: false,
      coAuthored: true,
    })
    expect(await lookUpPost(client(coAuthored), post.id, annaAccount)).toMatchObject({
      own: true,
      coAuthored: false,
    })
    expect(await lookUpPost(client(coAuthored), post.id, null)).toMatchObject({ coAuthored: false })
    expect(await lookUpPost(client(invited(true)), post.id, borisAccount)).toMatchObject({
      coAuthored: false,
    })
  })

  it('opens the published post in the editor for the co-author, and nothing taken off', async () => {
    expect(await loadPostForEdit(client(coAuthored), post.id, borisAccount)).toMatchObject({
      status: 'found',
      post: { id: post.id, revision: 4, coAuthored: true },
    })
    expect(await loadPostForEdit(client(coAuthored), post.id, annaAccount)).toMatchObject({
      post: { coAuthored: false },
    })
    expect(await loadPostForEdit(client({ ...coAuthored, status: 'draft' }), post.id, borisAccount)).toEqual({
      status: 'missing',
    })
  })

  it('calls the API of the co-author', async () => {
    const seen: string[] = []
    const calls = ownCoAuthor(
      createApiClient({
        baseUrl: 'http://api.test',
        fetch: async (request: Request) => {
          seen.push(`${request.method} ${new URL(request.url).pathname} ${await request.text()}`.trim())
          return request.method === 'DELETE' ? new Response(null, { status: 204 }) : Response.json(post)
        },
      }),
    )
    expect((await calls.invite(post.id, 'boris')).status).toBe(200)
    expect((await calls.accept(post.id)).status).toBe(200)
    expect((await calls.remove(post.id)).status).toBe(204)
    expect(seen).toEqual([
      `PUT /api/v1/posts/${post.id}/co-author {"nickname":"boris"}`,
      `POST /api/v1/posts/${post.id}/co-author/accept`,
      `DELETE /api/v1/posts/${post.id}/co-author`,
    ])
  })

  it('has «Редактировать» and «Соавтор» among a reader’s items, never the author’s other ones', () => {
    const ids = (own: boolean, edit: boolean, coAuthor: boolean) =>
      postMenuItems(
        own,
        noPostMenuFeatures,
        false,
        false,
        null,
        false,
        own,
        edit,
        false,
        null,
        null,
        coAuthor,
      ).map((item) => item.id)
    expect(ids(true, true, true)).toEqual(['edit', 'history', 'co-author', 'delete'])
    expect(ids(false, true, true)).toEqual(['edit', 'co-author', 'copy-link'])
    expect(ids(false, false, false)).toEqual(['copy-link'])
  })
})
