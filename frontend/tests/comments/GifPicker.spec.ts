import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import type { CommentsState } from '../../api/comments'
import type { GifPage, GifView } from '../../api/gifs'
import { attachmentInputs, type CommentAttachmentDraft } from '../../utils/comment-attachments'
import type { GifOperations } from '../../utils/gifs'
import { apiBaseKey } from '../../utils/post-blocks'

// The GIF picker of the comment form (E06-11, ADR-0162): «GIF» is shown only when the API says the search is on; the
// picker shows the trending GIFs, then the search, «Ещё», the empty and failed states and the favourites; the star keeps
// a GIF; a picked GIF is attached as an uploaded picture. Every preview is our API's address, never the provider's.
// The page against the fake API is in e2e/comment-gifs.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const found: CommentsState = { status: 'found', comments: [], maxDepth: 3 }

const gif = (id: string, favourite = false): GifView => ({
  ref: `ref-${id}`,
  id,
  title: `Кот ${id}`,
  width: 480,
  height: 270,
  favourite,
})

function operations(overrides: Partial<GifOperations> = {}): GifOperations {
  return {
    status: async () => true,
    search: vi.fn(async (q: string, cursor: string | null): Promise<GifPage> =>
      cursor
        ? { status: 'found', items: [gif('3')], next: null }
        : { status: 'found', items: q === '' ? [gif('1'), gif('2')] : [gif('9')], next: 'c1' },
    ),
    favourites: vi.fn(async (): Promise<GifPage> => ({
      status: 'found',
      items: [gif('7', true)],
      next: null,
    })),
    keep: vi.fn(async () => ({ status: 'done' as const })),
    drop: vi.fn(async () => ({ status: 'done' as const })),
    pick: vi.fn(async () => ({ status: 'picked' as const, media: 'm-gif' })),
    ...overrides,
  }
}

function mountTree(gifs: GifOperations | null, signedIn = true) {
  return mount(CommentTree, {
    props: { postId: 'p1', signedIn, state: found, authors: new Map(), branches: {}, gifs },
    global: { stubs, provide: { [apiBaseKey as symbol]: 'https://api.test' } },
    attachTo: document.body,
  })
}

const picker = () => document.querySelector('[data-testid="gif-picker"]')
const all = (testid: string) => [...document.querySelectorAll<HTMLElement>(`[data-testid="${testid}"]`)]

async function openPicker(view: ReturnType<typeof mountTree>) {
  await flushPromises()
  await view.get('[data-testid="comment-form-gif"]').trigger('click')
  await flushPromises()
}

beforeEach(() => {
  vi.useFakeTimers({ shouldAdvanceTime: true })
  const teleports = document.createElement('div')
  teleports.id = 'teleports'
  document.body.append(teleports)
})

afterEach(() => {
  vi.useRealTimers()
  localStorage.clear()
  document.body.innerHTML = ''
})

describe('GIF picker', () => {
  it('shows no «GIF» when the search is off, or without the operations', async () => {
    const off = mountTree(operations({ status: async () => false }))
    const none = mountTree(null)
    await flushPromises()

    expect(off.find('[data-testid="comment-form-gif"]').exists()).toBe(false)
    expect(none.find('[data-testid="comment-form-gif"]').exists()).toBe(false)
    expect(off.find('[data-testid="comment-form-photo"]').exists()).toBe(true)
  })

  it('opens on the trending GIFs, searches what is typed and pages with «Ещё»', async () => {
    const gifs = operations()
    const view = mountTree(gifs)
    await openPicker(view)

    expect(picker()).not.toBeNull()
    expect(gifs.search).toHaveBeenCalledWith('', null)
    const previews = all('gif-picker-pick').map((button) => button.querySelector('img')!.getAttribute('src'))
    expect(previews).toEqual([
      'https://api.test/api/v1/gifs/preview?ref=ref-1',
      'https://api.test/api/v1/gifs/preview?ref=ref-2',
    ])

    const query = document.querySelector<HTMLInputElement>('[data-testid="gif-picker-query"]')!
    query.value = 'кот'
    query.dispatchEvent(new Event('input'))
    await vi.advanceTimersByTimeAsync(500)
    await flushPromises()
    expect(gifs.search).toHaveBeenLastCalledWith('кот', null)
    expect(all('gif-picker-item')).toHaveLength(1)

    all('gif-picker-more')[0]!.click()
    await flushPromises()
    expect(gifs.search).toHaveBeenLastCalledWith('кот', 'c1')
    expect(all('gif-picker-item')).toHaveLength(2)
    expect(all('gif-picker-more')).toHaveLength(0)
  })

  it('says when nothing was found, and offers a retry when the search failed', async () => {
    let fail = true
    const gifs = operations({
      search: vi.fn(async (): Promise<GifPage> =>
        fail ? { status: 'error' } : { status: 'found', items: [], next: null },
      ),
    })
    const view = mountTree(gifs)
    await openPicker(view)

    expect(all('gif-picker-error')).toHaveLength(1)
    fail = false
    all('gif-picker-retry')[0]!.click()
    await flushPromises()
    expect(all('gif-picker-error')).toHaveLength(0)
    expect(all('gif-picker-empty')).toHaveLength(1)
  })

  it('keeps a GIF with the star and shows the favourites', async () => {
    const gifs = operations()
    const view = mountTree(gifs)
    await openPicker(view)

    const star = all('gif-picker-star')[0]!
    expect(star.getAttribute('aria-pressed')).toBe('false')
    star.click()
    await flushPromises()
    expect(gifs.keep).toHaveBeenCalledWith('ref-1')
    expect(all('gif-picker-star')[0]!.getAttribute('aria-pressed')).toBe('true')

    const favouritesTab = [...document.querySelectorAll<HTMLElement>('[role="tab"]')].find(
      (tab) => tab.textContent?.trim() === 'Избранное',
    )!
    favouritesTab.click()
    await flushPromises()
    expect(gifs.favourites).toHaveBeenCalled()
    expect(all('gif-picker-favourite')).toHaveLength(1)
  })

  it('says the favourites are full', async () => {
    const gifs = operations({ keep: vi.fn(async () => ({ status: 'full' as const })) })
    const view = mountTree(gifs)
    await openPicker(view)

    all('gif-picker-star')[0]!.click()
    await flushPromises()

    expect(all('gif-picker-notice')[0]!.textContent).toContain('Избранное заполнено')
    expect(all('gif-picker-star')[0]!.getAttribute('aria-pressed')).toBe('false')
  })

  it('attaches a picked GIF as an uploaded picture of its size and sends it', async () => {
    const gifs = operations()
    const view = mountTree(gifs)
    await openPicker(view)

    all('gif-picker-pick')[1]!.click()
    await flushPromises()

    expect(gifs.pick).toHaveBeenCalledWith('ref-2')
    expect(picker()).toBeNull()
    const attachment = view.get('[data-testid="comment-form-attachment"]')
    expect(attachment.attributes('data-state')).toBe('ready')
    expect(attachment.get('img').attributes('src')).toBe('https://api.test/api/v1/gifs/preview?ref=ref-2')
    await view.get('form').trigger('submit')
    const drafts = view.emitted('send')![0]![2] as CommentAttachmentDraft[]
    expect(attachmentInputs(drafts)).toEqual([{ media: 'm-gif', width: 480, height: 270 }])
  })

  it('shows why a picked GIF could not be attached', async () => {
    const view = mountTree(operations({ pick: vi.fn(async () => ({ status: 'error' as const })) }))
    await openPicker(view)

    all('gif-picker-pick')[0]!.click()
    await flushPromises()

    expect(view.get('[data-testid="comment-form-attachment-error"]').text()).toBe(
      'Не удалось прикрепить GIF.',
    )
  })
})
