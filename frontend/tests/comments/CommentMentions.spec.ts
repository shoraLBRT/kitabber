import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import {
  mentionSuggestions,
  type CommentMentionSource,
  type MentionSuggestion,
} from '../../api/comment-mentions'
import type { CommentsState } from '../../api/comments'
import { commentTextParts, composeMentions, splitMentions, storedForm } from '../../utils/comment-mentions'
import { commentDraftKey } from '../../utils/comment-draft'
import { comment } from './factory'

// Mentions in comments (E09-11, ADR-0165, docs/ui/comments.md): the stored form holds the blog's id, the page draws the
// blog's current name, and the form's suggestion offers the people of the discussion first. The page against the fake
// API is in e2e/comment-mentions.spec.ts.
const anna = '0193a1b2-0000-7000-8000-00000000000a'
const boris = '0193a1b2-0000-7000-8000-00000000000b'
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const person = (id: string, label: string, participant: boolean): MentionSuggestion => ({
  id,
  label,
  nickname: null,
  participant,
})

function source(
  participants: MentionSuggestion[] | null,
  blogs: MentionSuggestion[] | null,
): CommentMentionSource & { asked: string[] } {
  const asked: string[] = []
  return {
    asked,
    async participants(postId, q) {
      asked.push(`${postId}:${q}`)
      return participants
    },
    async blogs() {
      return blogs
    },
  }
}

describe('comment mentions', () => {
  it('compose the picked names into mentions and take them apart again', () => {
    const picked = new Map([['@Анна', anna]])
    const sent = composeMentions('Привет, @Анна! А @Анната — нет', picked)
    expect(sent).toBe(`Привет, <a data-mention="${anna}">@Анна</a>! А @Анната — нет`)
    expect(storedForm(sent)).toBe(`Привет, <a data-mention="${anna}"></a>! А @Анната — нет`)

    expect(splitMentions(sent)).toEqual({ text: 'Привет, @Анна! А @Анната — нет', picked })
    const renamed = splitMentions(storedForm(sent), { [anna]: { id: anna, name: 'Анна П.', nickname: null } })
    expect(renamed.text).toBe('Привет, @Анна П.! А @Анната — нет')
    expect(splitMentions(`<a data-mention="${boris}"></a>`).text).toBe('удалённый аккаунт')
  })

  it('draw a mention with the current name, a sent one with its own, a gone one without a link', () => {
    const parts = commentTextParts(
      `Да, <a data-mention="${anna}"></a> и <a data-mention="${boris}">@Борис</a>, <a data-mention="${anna.replace('a', 'c')}"></a>`,
      { [anna]: { id: anna, name: null, nickname: 'anna' } },
    )
    expect(parts).toEqual([
      { kind: 'text', text: 'Да, ' },
      { kind: 'mention', id: anna, label: '@anna', href: '/u/anna' },
      { kind: 'text', text: ' и ' },
      { kind: 'mention', id: boris, label: '@Борис', href: `/u/${boris}` },
      { kind: 'text', text: ', ' },
      { kind: 'mention', id: anna.replace('a', 'c'), label: 'удалённый аккаунт', href: null },
    ])
  })

  it('suggest the participants first, each blog once, eight at most', async () => {
    const many = Array.from({ length: 9 }, (_, i) => person(`b${i}`, `@Блог ${i}`, false))
    expect(
      (await mentionSuggestions(source([person('b3', '@Блог 3', true)], many), 'p1', 'бл'))!.map((s) => s.id),
    ).toEqual(['b3', 'b0', 'b1', 'b2', 'b4', 'b5', 'b6', 'b7'])
    expect(await mentionSuggestions(source(null, [many[0]!]), 'p1', 'бл')).toEqual([many[0]])
    expect(await mentionSuggestions(source(null, null), 'p1', 'бл')).toBeNull()
  })
})

describe('CommentForm mentions', () => {
  beforeEach(() => vi.useFakeTimers())
  afterEach(() => {
    vi.useRealTimers()
    localStorage.clear()
    document.body.innerHTML = ''
  })

  const found = (comments = [comment('1', null, 1)]): CommentsState => ({
    status: 'found',
    comments,
    maxDepth: 3,
  })

  function mountTree(mentions: CommentMentionSource, state = found()) {
    return mount(CommentTree, {
      props: {
        postId: 'p1',
        signedIn: true,
        state,
        authors: new Map(),
        branches: {},
        pending: {},
        failures: {},
        resume: 'post',
        mentions,
      },
      global: { stubs },
      attachTo: document.body,
    })
  }

  async function type(field: HTMLTextAreaElement, value: string) {
    await flushPromises()
    field.value = value
    field.setSelectionRange(value.length, value.length)
    field.dispatchEvent(new Event('input'))
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
  }

  it('offers the participants first after a pause and sends the picked one as a mention', async () => {
    const mentions = source([person(anna, '@Анна', true)], [person(boris, '@Борис', false)])
    const view = mountTree(mentions)
    const field = view.get<HTMLTextAreaElement>('[data-testid="comment-form-text"]')

    await type(field.element, 'Спасибо, @ан')
    expect(mentions.asked).toEqual(['p1:ан'])
    const items = view.findAll('[data-testid="comment-mention"]')
    expect(items.map((item) => item.findAll('span').map((span) => span.text()))).toEqual([
      ['@Анна', 'в обсуждении'],
      ['@Борис', ''],
    ])
    expect(items[0]!.attributes('data-participant')).toBe('true')

    await field.trigger('keydown', { key: 'Enter' })
    expect(view.find('[data-testid="comment-mentions"]').exists()).toBe(false)
    expect(field.element.value).toBe('Спасибо, @Анна ')
    expect(localStorage.getItem(commentDraftKey('p1', null))).toContain(`<a data-mention="${anna}">@Анна</a>`)

    await view.get('form').trigger('submit')
    expect(view.emitted('send')?.[0]?.[0]).toBe(`Спасибо, <a data-mention="${anna}">@Анна</a> `)
  })

  it('says when nothing is found or the suggestion failed, and Esc closes only the list', async () => {
    const view = mountTree(source([], []))
    const field = view.get<HTMLTextAreaElement>('[data-testid="comment-form-text"]')
    await type(field.element, '@zz')
    expect(view.get('[data-testid="comment-mentions"]').attributes('data-state')).toBe('empty')
    expect(view.get('[data-testid="comment-mentions"]').text()).toBe('Ничего не нашлось')
    await field.trigger('keydown', { key: 'Escape' })
    expect(view.find('[data-testid="comment-mentions"]').exists()).toBe(false)
    expect(view.find('[data-testid="comment-form-text"]').exists()).toBe(true)

    const failing = mountTree(source(null, null))
    const other = failing.get<HTMLTextAreaElement>('[data-testid="comment-form-text"]')
    await type(other.element, '@an')
    expect(failing.get('[data-testid="comment-mentions"]').text()).toBe('Не удалось загрузить подсказки')
  })

  it('shows «Ищем…» while it waits, and nothing for an e-mail address', async () => {
    const view = mountTree(source([], []))
    const field = view.get<HTMLTextAreaElement>('[data-testid="comment-form-text"]')
    await flushPromises()
    field.element.value = '@a'
    field.element.setSelectionRange(2, 2)
    field.element.dispatchEvent(new Event('input'))
    await flushPromises()
    expect(view.get('[data-testid="comment-mentions"]').text()).toBe('Ищем…')

    await type(field.element, 'mail@host')
    expect(view.find('[data-testid="comment-mentions"]').exists()).toBe(false)
  })

  it('draws the mentions of a comment with the blogs’ current names', () => {
    const mentioned = {
      ...comment('1', null, 1),
      text: `Привет, <a data-mention="${anna}"></a>`,
      mentions: { [anna]: { id: anna, name: 'Анна', nickname: 'anna' } },
    }
    const view = mountTree(source([], []), found([mentioned]))
    const link = view.get('[data-comment-id="1"] [data-testid="comment-mention-link"]')
    expect(link.text()).toBe('@Анна')
    expect(link.attributes('href')).toBe('/u/anna')
    expect(view.get('[data-comment-id="1"] [data-testid="comment-text"]').text()).toBe('Привет, @Анна')
  })
})
