import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import PostVersions from '../../components/post/PostVersions.vue'
import { useToast } from '../../composables/useToast'
import { hasHistory, type PostVersionsApi, type VersionOutcome } from '../../api/post-versions'
import { diffBlocks, diffWords } from '../../utils/version-diff'

// The history of versions of a post (E07-09, ADR-0156): what changed between two versions, the list, the states, and
// bringing a version back as a new one. The page against the fake API is in e2e/post-versions.spec.ts.
const postId = '0195f3a0-0000-7000-8000-0000000000c1'

const summary = (number: number, kind: string, current = false, restoredFrom: number | null = null) => ({
  number,
  kind,
  restoredFrom,
  createdAt: `2026-11-2${number}T10:00:00Z`,
  title: 'Про котов',
  words: 3,
  current,
})

const version = (
  number: number,
  title: string,
  texts: [string, string][],
  current = false,
  dropsPolls = false,
) => ({
  ...summary(number, number === 1 ? 'published' : 'edited', current),
  body: { version: 1, blocks: [] },
  title,
  cover: null,
  comments: 'everyone',
  blocks: texts.map(([id, text]) => ({ id, type: 'paragraph', text })),
  dropsPolls,
})

const ok = (body: unknown): VersionOutcome => ({ status: 200, body })

function fakeApi(overrides: Partial<PostVersionsApi> = {}): PostVersionsApi {
  const versions: Record<number, unknown> = {
    1: version(1, 'Про котов', [
      ['a', 'Коты любят спать'],
      ['b', 'Удалённый абзац'],
    ]),
    2: version(
      2,
      'Про котов и кошек',
      [
        ['a', 'Коты любят долго спать'],
        ['c', 'Новый абзац'],
      ],
      true,
    ),
  }
  return {
    list: vi.fn(async () => ok({ items: [summary(2, 'edited', true), summary(1, 'published')], cap: 50 })),
    get: vi.fn(async (_id: string, number: number) => ok(versions[number])),
    restore: vi.fn(async () => ok({ id: postId, revision: 5 })),
    ...overrides,
  }
}

let wrapper: ReturnType<typeof mount>
const mountVersions = async (api: PostVersionsApi) => {
  wrapper = mount(PostVersions, {
    props: { postId, revision: 4, api, open: true },
    attachTo: document.body,
    global: { stubs: { teleport: true } },
  })
  await flushPromises()
  return wrapper
}

afterEach(() => {
  wrapper?.unmount()
  useToast().clear()
})

describe('diffWords', () => {
  it('marks the words added and removed and keeps the rest', () => {
    expect(diffWords('Коты любят спать', 'Коты очень любят спать днём')).toEqual([
      { text: 'Коты ', kind: 'same' },
      { text: 'очень ', kind: 'added' },
      { text: 'любят спать', kind: 'same' },
      { text: ' днём', kind: 'added' },
    ])
    expect(diffWords('один два', 'один три')).toEqual([
      { text: 'один ', kind: 'same' },
      { text: 'два', kind: 'removed' },
      { text: 'три', kind: 'added' },
    ])
  })
})

describe('diffBlocks', () => {
  it('matches the blocks by id: added, removed, changed and kept, in reading order', () => {
    const before = [
      { id: 'a', type: 'paragraph', text: 'Один' },
      { id: 'b', type: 'paragraph', text: 'Два' },
      { id: 'c', type: 'image', text: '' },
    ]
    const after = [
      { id: 'a', type: 'paragraph', text: 'Один' },
      { id: 'd', type: 'paragraph', text: 'Новый' },
      { id: 'c', type: 'image', text: 'Подпись' },
    ]
    expect(diffBlocks(before, after)).toEqual([
      { kind: 'same', type: 'paragraph', text: 'Один' },
      { kind: 'removed', type: 'paragraph', text: 'Два' },
      { kind: 'added', type: 'paragraph', text: 'Новый' },
      { kind: 'changed', type: 'image', parts: [{ text: 'Подпись', kind: 'added' }] },
    ])
  })

  it('shows every block of the oldest version as added', () => {
    expect(diffBlocks([], [{ id: 'a', type: 'paragraph', text: 'Текст' }])).toEqual([
      { kind: 'added', type: 'paragraph', text: 'Текст' },
    ])
  })
})

describe('hasHistory', () => {
  it('is for a post published once that is not a repost', () => {
    expect(hasHistory({ publishedAt: '2026-11-20T10:00:00Z' })).toBe(true)
    expect(hasHistory({ publishedAt: null })).toBe(false)
    expect(hasHistory({ publishedAt: '2026-11-20T10:00:00Z', repostOfPostId: postId })).toBe(false)
  })
})

describe('PostVersions', () => {
  it('lists the versions, the newest first, and shows what the newest changed', async () => {
    const api = fakeApi()
    await mountVersions(api)

    const items = wrapper.findAll('[data-testid="post-version"]')
    expect(items.map((item) => item.text())).toEqual([
      expect.stringContaining('Версия 2 текущая'),
      expect.stringContaining('Версия 1'),
    ])
    expect(items[0]!.text()).toContain('правка')
    expect(items[1]!.text()).toContain('публикация')
    expect(items[0]!.attributes('aria-pressed')).toBe('true')
    expect(wrapper.get('[data-testid="post-version-title"]').get('ins').text()).toBe('и кошек')
    const changes = wrapper.findAll('[data-testid="post-version-change"]')
    expect(changes.map((change) => change.attributes('data-kind'))).toEqual(['changed', 'removed', 'added'])
    expect(changes[0]!.get('ins').text()).toBe('долго')
    expect(changes[1]!.get('del').text()).toBe('Удалённый абзац')
    expect(changes[2]!.get('ins').text()).toBe('Новый абзац')
    // The current version is not brought back.
    expect(wrapper.find('[data-testid="post-version-restore"]').exists()).toBe(false)
    expect(api.get).toHaveBeenCalledWith(postId, 2)
    expect(api.get).toHaveBeenCalledWith(postId, 1)
  })

  it('names the co-author whose edit made the version (E07-13)', async () => {
    const boris = { id: 'b2', type: 'personal', name: 'Борис', nickname: 'boris', avatarSources: [] }
    const items = [
      { ...summary(3, 'edited', true), byCoAuthor: true, coAuthor: null },
      { ...summary(2, 'edited'), byCoAuthor: true, coAuthor: boris },
      { ...summary(1, 'published'), byCoAuthor: false, coAuthor: null },
    ]
    await mountVersions(fakeApi({ list: vi.fn(async () => ok({ items, cap: 50 })) }))
    const lines = wrapper.findAll('[data-testid="post-version"]').map((line) => line.text())
    expect(lines[0]).toContain('соавтор: Пользователь')
    expect(lines[1]).toContain('соавтор: Борис')
    expect(lines[2]).not.toContain('соавтор')
  })

  it('brings an earlier version back after asking, and passes the post up', async () => {
    const api = fakeApi()
    await mountVersions(api)
    await wrapper.findAll('[data-testid="post-version"]')[1]!.trigger('click')
    await flushPromises()
    expect(wrapper.text()).toContain('Первая сохранённая версия')

    await wrapper.get('[data-testid="post-version-restore"]').trigger('click')
    expect(wrapper.text()).toContain('Вернуть версию 1?')
    expect(wrapper.find('[data-testid="post-version-polls"]').exists()).toBe(false)
    await wrapper.get('[data-testid="post-version-restore-confirm"]').trigger('click')
    await flushPromises()

    expect(api.restore).toHaveBeenCalledWith(postId, 1, 4)
    expect(wrapper.emitted('restored')).toEqual([[{ id: postId, revision: 5 }]])
    expect(wrapper.emitted('update:open')).toEqual([[false]])
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Версия 1 возвращена')
  })

  it('warns when the version has no poll the post has now, and says why a rollback failed', async () => {
    const api = fakeApi({
      get: vi.fn(async (_id: string, number: number) =>
        ok(version(number, 'Про котов', [['a', 'Текст']], number === 2, number === 1)),
      ),
      restore: vi.fn(async () => ({ status: 409, body: { code: 'posts.revision_conflict' } })),
    })
    await mountVersions(api)
    await wrapper.findAll('[data-testid="post-version"]')[1]!.trigger('click')
    await flushPromises()
    await wrapper.get('[data-testid="post-version-restore"]').trigger('click')
    expect(wrapper.get('[data-testid="post-version-polls"]').text()).toContain(
      'будет убран вместе с голосами',
    )

    await wrapper.get('[data-testid="post-version-restore-confirm"]').trigger('click')
    await flushPromises()

    expect(wrapper.emitted('restored')).toBeUndefined()
    expect(useToast().toasts.map((toast) => toast.message)).toContain(
      'Пост изменили, пока открыта история. Откройте её снова.',
    )
  })

  it('shows the empty history and a failure with a retry', async () => {
    await mountVersions(fakeApi({ list: vi.fn(async () => ok({ items: [], cap: 50 })) }))
    expect(wrapper.get('[data-testid="post-versions-empty"]').text()).toContain('Версий пока нет')
    wrapper.unmount()

    const list = vi
      .fn<PostVersionsApi['list']>()
      .mockResolvedValueOnce({ status: 500 })
      .mockResolvedValueOnce(ok({ items: [summary(1, 'published', true)], cap: 50 }))
    await mountVersions(fakeApi({ list }))
    expect(wrapper.get('[data-testid="post-versions-error"]').text()).toContain(
      'Не удалось загрузить историю версий',
    )
    await wrapper.get('[data-testid="post-versions-error"] button').trigger('click')
    await flushPromises()
    expect(wrapper.findAll('[data-testid="post-version"]')).toHaveLength(1)
  })
})
