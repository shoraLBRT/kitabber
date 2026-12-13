import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { createApiClient } from '../src/api/client'
import UserCard from '../src/components/UserCard.vue'
import UsersSection from '../src/components/UsersSection.vue'
import { displayName } from '../src/people'

// «Пользователи» (#167, ADR-0174): the search and the card. The role controls are an admin's only (roles.manage), the
// ban controls follow the right of each kind, and the personal data is asked for apart, with a reason.
const id = '0195f3a0-0000-7000-8000-0000000000a1'
const moderator = ['accounts.view', 'accounts.ban', 'reports.handle']
const admin = [...moderator, 'messages.ban', 'roles.manage', 'audit.read', 'accounts.private.view']

const card = {
  id,
  createdAt: '2026-11-01T10:00:00Z',
  status: 'active',
  roles: [],
  profile: { blogId: id, name: 'Алиса', nickname: 'alice', avatarSources: [], verified: false },
  bans: [
    {
      id: 'b1',
      accountId: id,
      kind: 'messages',
      until: null,
      reason: 'spam',
      note: null,
      appliedBy: id,
      appliedAt: '2026-11-02T10:00:00Z',
    },
  ],
  sanctions: [
    {
      id: 3,
      at: '2026-11-02T10:00:00Z',
      actorAccountId: id,
      action: 'applied',
      kind: 'ban_messages',
      postId: null,
      authorAccountId: id,
      reason: 'spam',
      note: 'Рассылка',
      sanctionId: 'b1',
      until: null,
    },
  ],
  roleHistory: [],
}

type Call = { method: string; path: string; body: string }

function fakeApi(answer: (call: Call) => { status?: number; body?: unknown } | undefined = () => undefined) {
  const calls: Call[] = []
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async (input: Request) => {
      const url = new URL(input.url)
      const call = { method: input.method, path: url.pathname + url.search, body: await input.text() }
      calls.push(call)
      const custom = answer(call)
      let body: unknown = custom?.body
      if (body === undefined) {
        if (url.pathname === `/api/v1/admin/accounts/${id}`) body = card
        else if (url.pathname === '/api/v1/admin/accounts')
          body = { items: [{ ...card, bans: ['messages'] }], nextCursor: null }
        else if (url.pathname === '/api/v1/moderation/reasons')
          body = [{ code: 'spam', title: 'Спам и обман' }]
        else body = null
      }
      const status = custom?.status ?? (body === null ? 204 : 200)
      return new Response(status === 204 ? null : JSON.stringify(body), {
        status,
        headers: { 'content-type': 'application/json' },
      })
    },
  })
  return { api, calls }
}

const tab = (wrapper: ReturnType<typeof mount>, name: string) =>
  wrapper.findAll('[role="tab"]').find((t) => t.text() === name)!

describe('the user card', () => {
  it('shows a moderator no role controls and no personal data, and only the bans of their rights', async () => {
    const { api } = fakeApi()
    const wrapper = mount(UserCard, { props: { api, accountId: id, permissions: moderator } })
    await flushPromises()

    expect(wrapper.findAll('[role="tab"]').map((t) => t.text())).toEqual(['Профиль', 'Санкции', 'Роли'])
    expect(wrapper.find('h2').text()).toBe('Алиса')
    expect(wrapper.text()).not.toContain('Показать персональные данные')
    // A messaging ban needs messages.ban: the moderator of the test lacks it.
    expect(wrapper.find('[data-testid="card-bans"] button').exists()).toBe(false)
    expect(wrapper.findAll('select[name="kind"] option').map((o) => o.text())).toEqual(['Только чтение'])

    await tab(wrapper, 'Роли').trigger('click')
    expect(wrapper.find('[data-testid="role-controls"]').exists()).toBe(false)
    expect(wrapper.text()).toContain('Роли назначает только администратор.')

    await tab(wrapper, 'Санкции').trigger('click')
    expect(wrapper.find('[data-testid="card-sanctions"]').text()).toContain('«Рассылка»')
    expect(wrapper.text()).toContain('Жалобы появятся')
  })

  it('lets an admin grant a role', async () => {
    const { api, calls } = fakeApi((call) =>
      call.method === 'DELETE'
        ? { status: 409, body: { code: 'last_admin', status: 409, title: 'The last admin' } }
        : undefined,
    )
    const wrapper = mount(UserCard, {
      props: { api, accountId: id, permissions: admin },
    })
    await flushPromises()
    await tab(wrapper, 'Роли').trigger('click')
    const buttons = wrapper.findAll('[data-testid="role-controls"] button')
    expect(buttons.map((b) => b.text())).toEqual(['Выдать роль', 'Выдать роль', 'Выдать роль'])

    await buttons[0]!.trigger('click')
    await flushPromises()
    expect(
      calls.some((c) => c.method === 'PUT' && c.path === `/api/v1/admin/roles/moderator/accounts/${id}`),
    ).toBe(true)
    expect(wrapper.find('[role="status"]').text()).toBe('Роль «Модератор платформы» выдана.')
  })

  it('shows the personal data only after a reason, and sends the reason', async () => {
    const { api, calls } = fakeApi((call) =>
      call.path.endsWith('/private')
        ? {
            body: {
              accountId: id,
              email: 'alice@example.com',
              emailConfirmedAt: null,
              hasPassword: true,
              signInMethods: [{ method: 'email', title: 'Почта', since: null }],
              devices: [],
              signIns: [
                {
                  at: '2026-12-10T09:30:00Z',
                  event: 'password',
                  provider: null,
                  succeeded: false,
                  network: '203.0.113.7',
                  device: 'Firefox, Linux',
                  userAgent: null,
                },
                {
                  at: '2026-12-09T08:00:00Z',
                  event: 'external',
                  provider: 'yandex',
                  succeeded: true,
                  network: '203.0.113.7',
                  device: null,
                  userAgent: null,
                },
              ],
            },
          }
        : undefined,
    )
    const wrapper = mount(UserCard, { props: { api, accountId: id, permissions: admin } })
    await flushPromises()
    expect(wrapper.text()).not.toContain('alice@example.com')

    const show = wrapper.findAll('button').find((b) => b.text() === 'Показать персональные данные')!
    await show.trigger('click')
    const form = wrapper.find('[data-testid="private-form"]')
    expect(form.find('button[type="submit"]').attributes('disabled')).toBeDefined()
    await form.find('textarea').setValue('Запрос правообладателя')
    await form.trigger('submit')
    await flushPromises()

    const post = calls.find((c) => c.method === 'POST')!
    expect(post.path).toBe(`/api/v1/admin/accounts/${id}/private`)
    expect(JSON.parse(post.body)).toEqual({ reason: 'Запрос правообладателя' })
    expect(wrapper.find('[data-testid="private-data"]').text()).toContain('alice@example.com')
    const signIns = wrapper.findAll('[data-testid="private-sign-ins"] li')
    expect(signIns).toHaveLength(2)
    expect(signIns[0]!.text()).toContain('вход по паролю · неудачно · сеть 203.0.113.7 · Firefox, Linux')
    expect(signIns[0]!.attributes('data-failed')).toBe('true')
    expect(signIns[1]!.text()).toContain('вход через yandex · успешно')
    expect(wrapper.find('[role="status"]').text()).toBe('Просмотр записан в журнал.')
  })

  it('lifts a ban of a kind the account may lift', async () => {
    const { api, calls } = fakeApi()
    const wrapper = mount(UserCard, { props: { api, accountId: id, permissions: admin } })
    await flushPromises()
    await wrapper.find('[data-testid="card-bans"] button').trigger('click')
    await flushPromises()
    expect(calls.some((c) => c.method === 'DELETE' && c.path.endsWith(`/accounts/${id}/bans/messages`))).toBe(
      true,
    )
    expect(wrapper.find('[role="status"]').text()).toBe('Бан снят.')
  })

  it('lets an admin put the mark of authenticity with the grounds and take it again', async () => {
    const { api, calls } = fakeApi((call) =>
      call.path.endsWith('/verification')
        ? {
            body: {
              blogId: id,
              verified: JSON.parse(call.body).verified,
              verifiedAt: JSON.parse(call.body).verified ? '2026-12-10T10:00:00Z' : null,
            },
          }
        : undefined,
    )
    const wrapper = mount(UserCard, {
      props: { api, accountId: id, permissions: [...admin, 'blogs.verify'] },
    })
    await flushPromises()
    expect(wrapper.find('[data-testid="card-verification"]').text()).toBe('Отметки нет.')

    const form = wrapper.find('[data-testid="verification-form"]')
    await form.find('input').setValue('  Сайт издательства ')
    await form.trigger('submit')
    await flushPromises()
    const put = calls.find((c) => c.method === 'PUT')!
    expect(put.path).toBe(`/api/v1/admin/blogs/${id}/verification`)
    expect(JSON.parse(put.body)).toEqual({ verified: true, note: 'Сайт издательства' })
    expect(wrapper.find('[data-testid="card-verification"]').text()).toBe('Блог отмечен как подлинный.')
    expect(wrapper.find('[role="status"]').text()).toBe('Отметка подлинности поставлена.')

    await form.trigger('submit')
    await flushPromises()
    expect(JSON.parse(calls.filter((c) => c.method === 'PUT')[1]!.body)).toEqual({
      verified: false,
      note: null,
    })
    expect(wrapper.find('button[type="submit"]').text()).toBe('Поставить отметку')
  })

  it('shows the mark but no controls without blogs.verify', async () => {
    const { api } = fakeApi()
    const wrapper = mount(UserCard, { props: { api, accountId: id, permissions: admin } })
    await flushPromises()
    expect(wrapper.find('[data-testid="card-verification"]').exists()).toBe(true)
    expect(wrapper.find('[data-testid="verification-form"]').exists()).toBe(false)
  })
})

describe('the users section', () => {
  it('lists the accounts and opens the card of one', async () => {
    const { api, calls } = fakeApi()
    const wrapper = mount(UsersSection, { props: { api, permissions: moderator } })
    await flushPromises()
    const item = wrapper.find('[data-testid="users-list"] button')
    expect(item.text()).toContain('Алиса')
    expect(item.text()).toContain('бан')

    await wrapper.find('input[name="q"]').setValue('@ali')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(calls.at(-1)!.path).toContain('q=%40ali')

    await wrapper.find('[data-testid="users-list"] button').trigger('click')
    await flushPromises()
    expect(wrapper.find('[data-testid="user-card"]').exists()).toBe(true)
  })

  it('says that only an admin searches by email', async () => {
    const { api } = fakeApi((call) =>
      call.path.includes('example.com')
        ? { status: 403, body: { code: 'admin.email_search_forbidden', status: 403, title: 'Forbidden' } }
        : undefined,
    )
    const wrapper = mount(UsersSection, { props: { api, permissions: moderator } })
    await flushPromises()
    await wrapper.find('input[name="q"]').setValue('alice@example.com')
    await wrapper.find('form').trigger('submit')
    await flushPromises()
    expect(wrapper.find('[role="alert"]').text()).toBe('Искать по почте может только администратор.')
  })

  it('names an account by its name, its nickname or its short id', () => {
    expect(displayName({ id, profile: { name: 'Алиса', nickname: 'alice' } })).toBe('Алиса')
    expect(displayName({ id, profile: { name: null, nickname: 'alice' } })).toBe('@alice')
    expect(displayName({ id, profile: null })).toBe('0195f3a0')
  })
})
