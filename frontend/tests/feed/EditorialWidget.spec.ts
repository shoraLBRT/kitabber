// E08-11 (#185, ADR-0196): the widget «Материалы редакции» above the main feeds — shown only with materials, each one
// link to its post with its title and blog, and the state of the widget from the read (loading, error, empty, ready).
// Against the fake API in both profiles: e2e/editorial-widget.spec.ts.
import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import EditorialWidget from '../../components/feed/EditorialWidget.vue'
import type { EditorialFeed } from '../../api/editorial'
import type { FeedPost } from '../../api/feeds'
import type { Post } from '../../api/posts'
import { editorialState, type EditorialState } from '../../composables/useEditorialFeed'

const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const blog = {
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  verified: false,
}

function item(id: string, title: string | null): FeedPost {
  const post = {
    id,
    blogId: blog.id,
    authorAccountId: '0195f3a0-0000-7000-8000-0000000000a1',
    title,
    slug: title ? 'zagolovok' : null,
    editorial: true,
  } as unknown as Post
  return { post, author: blog, topic: null, bestComment: null, pinned: false }
}

const first = item('0195f3a0-0000-7000-8000-0000000000c1', 'Итоги года')
const untitled = item('0195f3a0-0000-7000-8000-0000000000c2', null)

function mountWidget(state: EditorialState, posts: FeedPost[]) {
  return mount(EditorialWidget, { props: { state, posts }, global: { stubs } })
}

describe('EditorialWidget', () => {
  it('lists the materials as links to their posts with the blog of each', () => {
    const wrapper = mountWidget('ready', [first, untitled])
    const region = wrapper.get('[data-testid="editorial-widget"]')
    expect(region.find('h2').text()).toBe('Материалы редакции')
    const links = wrapper.findAll('[data-testid="editorial-widget-post"]')
    expect(links.map((link) => link.attributes('href'))).toEqual([
      `/u/anna/0195f3a0-0000-7000-8000-0000000000c1-zagolovok`,
      `/u/anna/0195f3a0-0000-7000-8000-0000000000c2`,
    ])
    expect(links[0]!.text()).toContain('Итоги года')
    expect(links[0]!.text()).toContain('Анна')
    expect(links[1]!.text()).toContain('Пост без заголовка')
  })

  it.each<EditorialState>(['loading', 'error', 'empty'])('shows nothing while %s', (state) => {
    const wrapper = mountWidget(state, [])
    expect(wrapper.find('[data-testid="editorial-widget"]').exists()).toBe(false)
  })

  it('shows nothing for a ready list without materials', () => {
    expect(mountWidget('ready', []).find('[data-testid="editorial-widget"]').exists()).toBe(false)
  })
})

describe('editorialState', () => {
  const found = (count: number): EditorialFeed => ({ posts: count ? [first] : [] })

  it('is loading until the read succeeds', () => {
    expect(editorialState('idle', null)).toBe('loading')
    expect(editorialState('pending', null)).toBe('loading')
  })

  it('is an error when the read fails', () => {
    expect(editorialState('error', null)).toBe('error')
  })

  it('is empty without materials and ready with them', () => {
    expect(editorialState('success', found(0))).toBe('empty')
    expect(editorialState('success', found(1))).toBe('ready')
  })
})
