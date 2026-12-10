import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { nextTick, ref } from 'vue'
import type { Profile } from '../../api/profiles'
import type { Post, PostLookup } from '../../api/posts'
import PostToc from '../../components/post/PostToc.vue'
import PostView from '../../components/post/PostView.vue'
import { activeHeading, hasToc, postTocKey, tocEntries, type PostTocSlot } from '../../utils/post-toc'

// E07-15, ADR-0154: the table of contents of a long read from its H2/H3 headings with the current section marked, the
// sheet that holds it on a narrow screen, and the reading time in the post's header.
const heading = (id: string, text: string, level: 2 | 3) => ({ id, type: 'header', data: { text, level } })

const blocks = [
  heading('a', 'Начало', 2),
  { id: 'p1', type: 'paragraph', data: { text: 'Текст' } },
  heading('b', 'Подробности <b>в</b>&nbsp;деталях', 3),
  heading('c', 'Итоги &amp; выводы', 2),
]

describe('tocEntries', () => {
  it('lists the H2 and H3 headings in order with their anchors and plain text', () => {
    expect(tocEntries({ version: 1, blocks })).toEqual([
      { id: 'h-a', level: 2, text: 'Начало' },
      { id: 'h-b', level: 3, text: 'Подробности в деталях' },
      { id: 'h-c', level: 2, text: 'Итоги & выводы' },
    ])
  })

  it('leaves out empty headings and anything that is not a document', () => {
    expect(tocEntries({ blocks: [heading('a', '<b> </b>', 2), heading('x', 'Без уровня', 4 as 2)] })).toEqual(
      [],
    )
    expect(tocEntries(null)).toEqual([])
    expect(tocEntries('text')).toEqual([])
  })

  it('needs three headings for a table', () => {
    const entries = tocEntries({ blocks })
    expect(hasToc(entries)).toBe(true)
    expect(hasToc(entries.slice(0, 2))).toBe(false)
  })
})

describe('activeHeading', () => {
  const tops = (...values: number[]) => values.map((top, i) => ({ id: `h${i}`, top }))

  it('is the last heading above the reading line', () => {
    expect(activeHeading(tops(-500, -20, 300), 100)).toBe('h1')
    expect(activeHeading(tops(-500, -20, 90), 100)).toBe('h2')
  })

  it('is none above the first heading', () => {
    expect(activeHeading(tops(200, 900), 100)).toBeNull()
    expect(activeHeading([], 100)).toBeNull()
  })
})

describe('PostToc', () => {
  const entries = tocEntries({ blocks })

  it('is a navigation «Оглавление» with the current section marked', () => {
    const wrapper = mount(PostToc, { props: { entries, active: 'h-b' } })
    expect(wrapper.get('nav').attributes('aria-label')).toBe('Оглавление')
    const links = wrapper.findAll('[data-testid="post-toc-link"]')
    expect(links.map((link) => link.text())).toEqual(['Начало', 'Подробности в деталях', 'Итоги & выводы'])
    expect(links.map((link) => link.attributes('href'))).toEqual(['#h-a', '#h-b', '#h-c'])
    expect(links.map((link) => link.attributes('aria-current'))).toEqual([undefined, 'location', undefined])
    expect(links[1]!.element.closest('li')!.classList).toContain('post-toc__item--sub')
  })

  it('asks to go to a heading on a click', async () => {
    const wrapper = mount(PostToc, { props: { entries, active: null } })
    await wrapper.findAll('[data-testid="post-toc-link"]')[2]!.trigger('click')
    expect(wrapper.emitted('go')).toEqual([['h-c']])
  })
})

describe('PostView with a table of contents', () => {
  const author: Profile = {
    id: '0195f3a0-0000-7000-8000-0000000000b1',
    type: 'personal',
    name: 'Анна',
    nickname: 'anna',
    description: null,
    registeredAt: null,
    avatarId: null,
    avatarUrl: null,
    avatarSources: [],
    verified: false,
    subscriberCount: 0,
    subscribed: false,
    blocked: false,
    onboardingPending: false,
    notifyNewPosts: false,
    hidden: false,
    noIndex: false,
    cover: null,
  }
  const post = (extra: Partial<Post> = {}): Post => ({
    id: '0195f3a0-0000-7000-8000-0000000000c1',
    blogId: author.id,
    authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
    title: 'Лонгрид',
    slug: 'longrid',
    body: { version: 1, blocks } as unknown as Post['body'],
    status: 'published',
    origin: 'native',
    source: null,
    createdAt: '2026-11-20T10:00:00Z',
    updatedAt: '2026-11-20T10:00:00Z',
    publishedAt: '2026-11-20T10:00:00Z',
    images: {},
    imagePreviews: {},
    mentions: {},
    viewCount: 0,
    revision: 1,
    comments: 'everyone',
    readingMinutes: 7,
    underReview: false,
    premoderated: false,
    editorial: false,
    homePinned: false,
    noIndex: false,
    ...extra,
  })
  const found = (p: Post): PostLookup => ({
    status: 'found',
    post: p,
    blog: author,
    author,
    path: '/u/anna/x',
    own: false,
  })
  const stubs = {
    NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' },
    PostComments: { template: '<div />' },
    PostRepostsSection: { template: '<div />' },
  }

  // The observer the view watches the headings with: the test calls it as a scroll would.
  let notify: () => void = () => {}
  class FakeObserver {
    constructor(callback: () => void) {
      notify = callback
    }
    observe() {}
    disconnect() {}
  }

  afterEach(() => {
    vi.unstubAllGlobals()
    document.body.innerHTML = ''
  })

  const mountView = (p: Post, slot = ref<PostTocSlot | null>(null)) => {
    document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
    return mount(PostView, {
      props: { state: found(p) },
      global: { stubs, provide: { [postTocKey as symbol]: slot } },
      attachTo: '#app',
    })
  }

  it('shows the reading time in the header, none under a minute', () => {
    expect(mountView(post()).get('[data-testid="post-reading-time"]').text()).toBe('Время чтения: 7 мин')
    expect(
      mountView(post({ readingMinutes: 0 }))
        .find('[data-testid="post-reading-time"]')
        .exists(),
    ).toBe(false)
  })

  it('marks the section whose heading is above the reading line, in the right column too', async () => {
    vi.stubGlobal('IntersectionObserver', FakeObserver)
    const slot = ref<PostTocSlot | null>(null)
    const wrapper = mountView(post(), slot)
    const top = (id: string, value: number) =>
      vi
        .spyOn(document.getElementById(id)!, 'getBoundingClientRect')
        .mockReturnValue({ top: value } as DOMRect)
    top('h-a', -400)
    top('h-b', 50)
    top('h-c', 2000)
    notify()
    await nextTick()

    expect(slot.value?.entries.map((entry) => entry.id)).toEqual(['h-a', 'h-b', 'h-c'])
    expect(slot.value?.active).toBe('h-b')
    await wrapper.get('[data-testid="post-toc-open"]').trigger('click')
    const current = document.querySelector('[data-testid="post-toc"] [aria-current="location"]')
    expect(current?.textContent).toBe('Подробности в деталях')
  })

  it('opens the table in a sheet and goes to the chosen heading', async () => {
    const scrolled = vi.fn()
    const wrapper = mountView(post())
    await wrapper.get('[data-testid="post-toc-open"]').trigger('click')
    const sheet = document.querySelector('[data-presentation="sheet"]')
    expect(sheet?.querySelector('nav[aria-label="Оглавление"]')).not.toBeNull()

    const target = document.getElementById('h-c')!
    target.scrollIntoView = scrolled
    ;(sheet!.querySelectorAll('[data-testid="post-toc-link"]')[2] as HTMLElement).click()
    await nextTick()
    await nextTick()

    expect(document.querySelector('[data-presentation="sheet"]')).toBeNull()
    expect(scrolled).toHaveBeenCalledWith(expect.objectContaining({ block: 'start' }))
    expect(document.activeElement).toBe(target)
  })

  it('has no table with fewer than three headings, nor in a repost', () => {
    const short = post({ body: { version: 1, blocks: blocks.slice(0, 3) } as unknown as Post['body'] })
    const slot = ref<PostTocSlot | null>(null)
    expect(mountView(short, slot).find('[data-testid="post-toc-open"]').exists()).toBe(false)
    expect(slot.value).toBeNull()
    const repost = post({
      repostOfPostId: '0195f3a0-0000-7000-8000-0000000000c2',
      body: { version: 1, blocks: [] } as unknown as Post['body'],
    })
    expect(mountView(repost).find('[data-testid="post-toc-open"]').exists()).toBe(false)
  })
})
