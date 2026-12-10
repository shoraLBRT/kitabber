import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import FeedCard from '../../components/feed/FeedCard.vue'
import type { FeedBlog, FeedPost } from '../../api/feeds'
import type { Post } from '../../api/posts'

// The card of a post in a feed (E08-02, FR-FEED, ADR-0052): the author, the topic, the date, the title and the blocks;
// a short post whole, a longread cut with «Показать полностью». Both profiles against the fake API: e2e/feed.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const anna: FeedBlog = {
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  verified: false,
}
const books: FeedBlog = {
  id: '0195f3a0-0000-7000-8000-0000000000b4',
  type: 'topic',
  name: 'Книги',
  nickname: 'books',
  avatarSources: [],
  verified: false,
}

function paragraphs(count: number, text = 'Абзац'): unknown[] {
  return Array.from({ length: count }, (_, n) => ({
    id: `b${n}`,
    type: 'paragraph',
    data: { text: `${text} ${n + 1}.` },
  }))
}

function item(
  blocks: unknown[],
  extra: Partial<FeedPost> = {},
  title: string | null = 'Заголовок',
): FeedPost {
  const post: Post = {
    id: '0195f3a0-0000-7000-8000-0000000000c1',
    blogId: anna.id,
    authorAccountId: '0195f3a0-0000-7000-8000-000000000001',
    title,
    slug: title ? 'zagolovok' : null,
    body: { version: 1, blocks } as unknown as Post['body'],
    status: 'published',
    origin: 'native',
    source: null,
    createdAt: '2026-11-20T10:00:00Z',
    updatedAt: '2026-11-20T10:00:00Z',
    publishedAt: '2026-11-20T10:05:00Z',
    images: {},
    imagePreviews: {},
    mentions: {},
    viewCount: 0,
    revision: 1,
    comments: 'everyone',
    readingMinutes: 0,
    underReview: false,
    premoderated: false,
    editorial: false,
    homePinned: false,
    noIndex: false,
  }
  return { post, author: anna, topic: null, bestComment: null, pinned: false, ...extra }
}

const mountCard = (feedItem: FeedPost) => mount(FeedCard, { props: { item: feedItem }, global: { stubs } })

describe('FeedCard', () => {
  it('shows the own cover under the title, leading to the post; the pictures wait for «Показать полностью» (E05-24)', async () => {
    const cover = {
      media: '0195f3a0-0000-7000-8000-0000000000e1',
      sources: [{ url: 'https://img.test/cover-640.webp', width: 640 }],
      preview: null,
      openGraphImage: 'https://img.test/cover.jpg',
    }
    const blocks = [
      {
        id: 'i0',
        type: 'image',
        data: { media: '0195f3a0-0000-7000-8000-0000000000e2', width: 800, height: 600 },
      },
      ...paragraphs(1),
    ]
    expect(mountCard(item(blocks)).find('[data-testid="feed-card-cover"]').exists()).toBe(false)

    const plain = item(blocks)
    const covered = mountCard({ ...plain, post: { ...plain.post, cover } })
    const link = covered.get('[data-testid="feed-card-cover"]')
    expect(link.attributes('href')).toBe('/u/anna/0195f3a0-0000-7000-8000-0000000000c1-zagolovok')
    expect(link.get('img').attributes('srcset')).toContain('https://img.test/cover-640.webp 640w')
    expect(covered.find('[data-testid="post-image-open"]').exists()).toBe(false)
    await covered.get('[data-testid="feed-card-more"]').trigger('click')
    expect(covered.find('[data-testid="feed-card-cover"]').exists()).toBe(false)
    expect(covered.find('[data-testid="post-image-open"]').exists()).toBe(true)
  })

  it('shows the author, the date and the title, leading to the canonical address of the post', () => {
    const wrapper = mountCard(item(paragraphs(1)))
    expect(wrapper.get('[data-testid="feed-card-author"] .feed-card__name').text()).toBe('Анна')
    expect(wrapper.get('[data-testid="feed-card-author"]').attributes('href')).toBe('/u/anna')
    expect(wrapper.find('[data-testid="feed-card-topic"]').exists()).toBe(false)
    expect(wrapper.get('time').attributes('datetime')).toBe('2026-11-20T10:05:00Z')
    expect(wrapper.get('time').text()).toMatch(/^20 ноября\D+10:05$/)
    expect(wrapper.get('h2').text()).toBe('Заголовок')
    expect(wrapper.get('[data-testid="feed-card-title"]').attributes('href')).toBe(
      '/u/anna/0195f3a0-0000-7000-8000-0000000000c1-zagolovok',
    )
  })

  it('marks a material of the platform «Материал редакции», also inside a repost (E07-14)', () => {
    const marked = item(paragraphs(1))
    marked.post.editorial = true
    expect(mountCard(marked).get('[data-testid="feed-card-editorial"]').text()).toBe('Материал редакции')
    expect(
      mountCard(item(paragraphs(1)))
        .find('[data-testid="feed-card-editorial"]')
        .exists(),
    ).toBe(false)
  })

  it('shows the moderation warning with its explanation above the post, and none without it (E15-06)', () => {
    const warned = item(paragraphs(1))
    warned.post.moderationWarning = 'Факты не подтверждены.'
    const warning = mountCard(warned).get('[data-testid="moderation-warning"]')
    expect(warning.attributes('role')).toBe('note')
    expect(warning.text()).toContain('Предупреждение от модерации')
    expect(warning.get('[data-testid="moderation-warning-text"]').text()).toBe('Факты не подтверждены.')
    expect(
      mountCard(item(paragraphs(1)))
        .find('[data-testid="moderation-warning"]')
        .exists(),
    ).toBe(false)
  })

  it('marks the post pinned on the main feeds «Закреплено» above its mark (E07-14)', () => {
    const pinned = item(paragraphs(1), { pinned: true })
    pinned.post.editorial = true
    pinned.post.homePinned = true
    const card = mountCard(pinned)
    expect(card.findAll('.feed-card__pinned').map((p) => p.text())).toEqual([
      'Закреплено',
      'Материал редакции',
    ])
  })

  it('marks the post pinned at the top of the blog «Закреплено», and only that one (E04-07)', () => {
    expect(
      mountCard(item(paragraphs(1), { pinned: true }))
        .get('[data-testid="feed-card-pinned"]')
        .text(),
    ).toBe('Закреплено')
    expect(
      mountCard(item(paragraphs(1)))
        .find('[data-testid="feed-card-pinned"]')
        .exists(),
    ).toBe(false)
  })

  it('shows the view count with its plural form (E07-06)', () => {
    const views = (count: number) => {
      const card = mountCard(item(paragraphs(1)))
      const post = { ...card.props('item').post, viewCount: count }
      return mountCard({ ...card.props('item'), post })
        .get('[data-testid="feed-card-views"]')
        .text()
        .replace(/\s/g, ' ')
    }
    expect(views(0)).toBe('0 просмотров')
    expect(views(1)).toBe('1 просмотр')
    expect(views(3)).toBe('3 просмотра')
    expect(views(1234)).toBe('1 234 просмотра')
  })

  it('shows the reading time after the date, none under a minute (E07-15)', () => {
    const card = mountCard(item(paragraphs(1)))
    expect(card.find('[data-testid="feed-card-reading-time"]').exists()).toBe(false)
    const post = { ...card.props('item').post, readingMinutes: 12 }
    const long = mountCard({ ...card.props('item'), post })
    expect(long.get('[data-testid="feed-card-reading-time"]').text()).toBe('Время чтения: 12 мин')
  })

  it('marks a post from Telegram, leading to the original unless the author hid the link (E19-12, FR-TG-5)', () => {
    const plain = mountCard(item(paragraphs(1)))
    expect(plain.find('[data-testid="telegram-mark"]').exists()).toBe(false)

    const base = item(paragraphs(1))
    const source = { channel: '-1001', message: '42', url: 'https://t.me/zapiski/42' }
    const linked = mountCard({ ...base, post: { ...base.post, origin: 'telegram', source } })
    const mark = linked.get('[data-testid="telegram-mark"]')
    expect(mark.element.tagName).toBe('A')
    expect(mark.attributes('href')).toBe('https://t.me/zapiski/42')
    expect(mark.attributes('rel')).toContain('noopener')
    expect(mark.text()).toContain('из Telegram')

    const hidden = mountCard({
      ...base,
      post: { ...base.post, origin: 'telegram', source: { ...source, url: null } },
    })
    const bare = hidden.get('[data-testid="telegram-mark"]')
    expect(bare.element.tagName).toBe('SPAN')
    expect(bare.text()).toBe('из Telegram')
  })

  it('shows the topic of a post in a topic and leads to the post there', () => {
    const wrapper = mountCard(item(paragraphs(1), { topic: books }))
    expect(wrapper.get('[data-testid="feed-card-topic"]').text()).toBe('Книги')
    expect(wrapper.get('[data-testid="feed-card-topic"]').attributes('href')).toBe('/books')
    expect(wrapper.get('[data-testid="feed-card-date"]').attributes('href')).toBe(
      '/books/0195f3a0-0000-7000-8000-0000000000c1-zagolovok',
    )
  })

  it('without the author still leads to the post by its blog id', () => {
    const wrapper = mountCard(item(paragraphs(1), { author: null }, null))
    expect(wrapper.find('[data-testid="feed-card-author"]').exists()).toBe(false)
    expect(wrapper.find('h2').exists()).toBe(false)
    expect(wrapper.get('[data-testid="feed-card-date"]').attributes('href')).toBe(
      `/u/${anna.id}/0195f3a0-0000-7000-8000-0000000000c1`,
    )
  })

  it('shows a short post whole, with no «Показать полностью»', () => {
    const wrapper = mountCard(item(paragraphs(3)))
    expect(wrapper.findAll('.post-blocks__text')).toHaveLength(3)
    expect(wrapper.find('[data-testid="feed-card-more"]').exists()).toBe(false)
  })

  it('cuts a longread to its first blocks and opens the rest in place', async () => {
    const wrapper = mountCard(item(paragraphs(6)))
    expect(wrapper.findAll('.post-blocks__text')).toHaveLength(3)
    expect(wrapper.text()).not.toContain('Абзац 4.')
    const more = wrapper.get('[data-testid="feed-card-more"]')
    expect(more.text()).toBe('Показать полностью')

    await more.trigger('click')

    expect(wrapper.findAll('.post-blocks__text')).toHaveLength(6)
    expect(wrapper.text()).toContain('Абзац 6.')
    expect(wrapper.find('[data-testid="feed-card-more"]').exists()).toBe(false)
  })

  // E08-15, ADR-0062: the best comment under the card, chosen by the server; none for a post without comments.
  it('has no best comment block for a post without comments', () => {
    const wrapper = mountCard(item(paragraphs(1)))
    expect(wrapper.find('[data-testid="feed-best-comment"]').exists()).toBe(false)
  })

  it('shows the best comment with its author and leads to it on the post page', () => {
    const boris: FeedBlog = {
      ...anna,
      id: '0195f3a0-0000-7000-8000-0000000000b2',
      name: 'Борис',
      nickname: 'boris',
    }
    const id = '0195f3a0-0000-7000-8000-0000000000d1'
    const wrapper = mountCard(
      item(paragraphs(6), { bestComment: { id, author: boris, guestName: null, text: 'Хороший пост.' } }),
    )
    const block = wrapper.get('[data-testid="feed-best-comment"]')
    expect(block.get('[data-testid="feed-best-comment-author"]').text()).toBe('Борис')
    expect(block.get('[data-testid="feed-best-comment-text"]').text()).toBe('Хороший пост.')
    expect(block.attributes('href')).toBe(
      `/u/anna/0195f3a0-0000-7000-8000-0000000000c1-zagolovok#comment-${id}`,
    )
    // The last block of the card: under the post, even a longread cut short.
    expect(wrapper.get('article').element.lastElementChild).toBe(block.element)
  })

  // E07-13, ADR-0232.
  it('names the co-author after the author, and nobody without one', () => {
    const boris: FeedBlog = {
      ...anna,
      id: '0195f3a0-0000-7000-8000-0000000000b2',
      name: 'Борис',
      nickname: 'boris',
    }
    const alone = item(paragraphs(1))
    expect(mountCard(alone).find('[data-testid="feed-card-co-author"]').exists()).toBe(false)
    const link = mountCard({ ...alone, post: { ...alone.post, coAuthor: boris } }).get(
      '[data-testid="feed-card-co-author"]',
    )
    expect(link.text()).toBe('Борис')
    expect(link.attributes('href')).toBe('/u/boris')
  })

  it('names the outside author of a guest comment', () => {
    const wrapper = mountCard(
      item(paragraphs(1), {
        bestComment: {
          id: '0195f3a0-0000-7000-8000-0000000000d2',
          author: null,
          guestName: 'Гость из Telegram',
          text: 'Привет из канала.',
        },
      }),
    )
    expect(wrapper.get('[data-testid="feed-best-comment-author"]').text()).toBe('Гость из Telegram')
  })
})
