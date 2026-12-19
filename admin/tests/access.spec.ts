import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import { accountFor, hasPanelAccess, roleTitle, sectionFor, sections, visibleSections } from '../src/access'
import { createApiClient } from '../src/api/client'
import AppShell from '../src/components/AppShell.vue'

// The access gate and the navigation by the account's rights (#160, ADR-0170). The rights are those
// GET /api/v1/account/roles answers for each role (ADR-0168).
const user = ['content.read', 'content.write', 'reports.create']
const topicModerator = [...user, 'topic.posts.remove', 'topic.posts.pin', 'topic.comments.delete']
const moderator = [
  ...topicModerator,
  'reports.handle',
  'accounts.ban',
  'posts.unpublish',
  'posts.warn',
  'review.queue',
  'accounts.view',
]
const editor = [...moderator, 'editorial.publish', 'home.pin']
const admin = [
  ...editor,
  'roles.manage',
  'audit.read',
  'topics.manage',
  'dictionaries.manage',
  'achievements.manage',
  'settings.manage',
  'antispam.manage',
  'posts.legal.block',
  'metrics.view',
]
const ids = (list: { id: string }[]) => list.map((s) => s.id)

describe('access to the panel', () => {
  it('opens to moderators, editors and admins only', () => {
    expect(hasPanelAccess([])).toBe(false)
    expect(hasPanelAccess(user)).toBe(false)
    expect(hasPanelAccess(topicModerator)).toBe(false)
    expect(hasPanelAccess(moderator)).toBe(true)
    expect(hasPanelAccess(editor)).toBe(true)
    expect(hasPanelAccess(admin)).toBe(true)
  })

  it('shows each section only to the rights that open it', () => {
    expect(ids(visibleSections(user))).toEqual([])
    expect(ids(visibleSections(moderator))).toEqual(['moderation', 'review', 'appeals', 'warnings', 'users'])
    expect(ids(visibleSections(editor))).toEqual([
      'moderation',
      'review',
      'appeals',
      'warnings',
      'users',
      'editorial',
    ])
    expect(ids(visibleSections(admin))).toEqual([
      'moderation',
      'review',
      'appeals',
      'warnings',
      'antispam',
      'users',
      'topics',
      'dictionaries',
      'achievements',
      'pages',
      'legal',
      'editorial',
      'journal',
      'metrics',
    ])
    expect(ids(visibleSections(['review.queue']))).toEqual(['review'])
    expect(ids(visibleSections(['audit.read']))).toEqual(['journal'])
    expect(ids(visibleSections(['metrics.view']))).toEqual(['metrics'])
    expect(ids(visibleSections(['settings.manage']))).toEqual(['pages'])
    expect(ids(visibleSections(['achievements.manage']))).toEqual(['achievements'])
    expect(ids(visibleSections(['posts.legal.block']))).toEqual(['legal'])
    expect(ids(visibleSections(['home.pin']))).toEqual(['editorial'])
    expect(ids(visibleSections(['posts.warn']))).toEqual(['moderation', 'warnings'])
    expect(ids(visibleSections(['reports.handle']))).toEqual(['moderation', 'appeals'])
  })

  it('opens the section of the hash only when the rights allow it', () => {
    expect(sectionFor('#journal', admin)?.id).toBe('journal')
    expect(sectionFor('#journal', moderator)?.id).toBe('moderation')
    expect(sectionFor('', admin)?.id).toBe('moderation')
    expect(sectionFor('#users', user)).toBeUndefined()
    expect(sectionFor('#users', moderator)?.id).toBe('users')
  })

  it('opens a user card by the hash and never a section the rights do not open', () => {
    const id = '0195f3a0-0000-7000-8000-0000000000a1'
    expect(sectionFor(`#users/${id}`, moderator)?.id).toBe('users')
    expect(accountFor(`#users/${id}`)).toBe(id)
    expect(accountFor('#users')).toBeNull()
    expect(accountFor('#users/<script>')).toBeNull()
    expect(sectionFor('#antispam', moderator)?.id).toBe('moderation')
    expect(sectionFor('#antispam', admin)?.id).toBe('antispam')
  })

  it('names the placeholders after the issues that build them', () => {
    expect(sections.filter((s) => s.issue).map((s) => [s.id, s.issue])).toEqual([['moderation', 161]])
  })

  it('titles the highest role', () => {
    expect(roleTitle(['moderator', 'admin'])).toBe('Администратор')
    expect(roleTitle(['editor'])).toBe('Редакция')
    expect(roleTitle([])).toBe('Пользователь')
  })
})

describe('AppShell', () => {
  const api = createApiClient({
    baseUrl: 'http://api.test',
    fetch: async () => new Response('[]', { headers: { 'content-type': 'application/json' } }),
  })

  it('lists the sections of the rights and signs out from the header', async () => {
    const wrapper = mount(AppShell, { props: { api, roles: ['moderator'], permissions: moderator } })
    expect(wrapper.findAll('nav a').map((a) => a.text())).toEqual([
      'Модерация',
      'Проверка',
      'Обжалования',
      'Предупреждения',
      'Пользователи',
    ])
    expect(wrapper.find('[data-testid="account-role"]').text()).toBe('Модератор платформы')
    expect(wrapper.find('h1').text()).toBe('Модерация')
    await wrapper.find('button').trigger('click')
    expect(wrapper.emitted('sign-out')).toHaveLength(1)
  })

  it('opens the journal of an admin by the hash and reads both journals', async () => {
    window.location.hash = '#journal'
    const wrapper = mount(AppShell, { props: { api, roles: ['admin'], permissions: admin } })
    await flushPromises()
    expect(wrapper.findAll('nav a').map((a) => a.text())).toEqual([
      'Модерация',
      'Проверка',
      'Обжалования',
      'Предупреждения',
      'Антиспам',
      'Пользователи',
      'Темы',
      'Справочники',
      'Ачивки',
      'Страницы',
      'Требования закона',
      'Редакция',
      'Журнал',
      'Метрики',
    ])
    expect(wrapper.find('nav a[aria-current="page"]').text()).toBe('Журнал')
    expect(wrapper.findAll('h2').map((h) => h.text())).toEqual(['Модерация', 'Роли'])
    expect(wrapper.text()).toContain('Записей пока нет.')
    window.location.hash = ''
  })
})
