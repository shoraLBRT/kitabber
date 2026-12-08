import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { nextTick } from 'vue'
import CommentTree from '../../components/comments/CommentTree.vue'
import { useBottomFormState } from '../../composables/useBottomForm'
import type { CommentFailure } from '../../components/comments/context'
import { comment } from './factory'

// The comment form pinned to the bottom of a phone (E09-16, ADR-0226): which form is there, what closes it and what the
// shell is told. Where it lies over the keyboard is seen in a browser, e2e/comment-form-phone.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }
const { pinned } = useBottomFormState()

let phone = true
let changed: Array<() => void> = []
let view: ReturnType<typeof mountTree> | undefined

function mountTree(failures: Record<string, CommentFailure> = {}, empty = false) {
  return mount(CommentTree, {
    props: {
      postId: 'p1',
      signedIn: true,
      state: {
        status: 'found' as const,
        comments: empty ? [] : [comment('1', null, 1), comment('2', null, 1)],
        maxDepth: 3,
      },
      authors: new Map(),
      branches: {},
      failures,
      gifs: null,
      mentions: null,
      upload: async () => ({ status: 'error' as const }),
    },
    global: { stubs },
    attachTo: document.body,
  })
}

async function resize(toPhone: boolean) {
  phone = toPhone
  changed.forEach((update) => update())
  await nextTick()
}

const item = (id: string) => view!.get(`[data-comment-id="${id}"]`)
const reply = (id: string) => item(id).get('[data-testid="comment-reply"]')

beforeEach(() => {
  phone = true
  changed = []
  vi.spyOn(window, 'matchMedia').mockImplementation(
    (query) =>
      ({
        get matches() {
          return phone
        },
        media: query,
        addEventListener: (_: string, update: () => void) => changed.push(update),
        removeEventListener: () => {},
      }) as unknown as MediaQueryList,
  )
})

afterEach(() => {
  view?.unmount()
  view = undefined
  expect(pinned.value).toBeNull()
  vi.restoreAllMocks()
  localStorage.clear()
})

describe('CommentForm on a phone', () => {
  it('is pinned once opened, «Комментарий…» kept in its place, and closes by its button', async () => {
    view = mountTree()
    expect(pinned.value).toBeNull()
    await view.get('[data-testid="comment-form-open"]').trigger('click')
    await nextTick()
    expect(pinned.value).toBe('post')
    expect(document.activeElement).toBe(view.get('textarea').element)
    expect(view.find('[data-testid="comment-form-open"]').exists()).toBe(true)
    expect(view.get('[data-testid="comment-form-title"]').text()).toBe('Новый комментарий')

    await view.get('textarea').setValue('Потом')
    await view.get('[data-testid="comment-form-cancel"]').trigger('click')
    await nextTick()
    expect(pinned.value).toBeNull()
    expect(document.activeElement).toBe(view.get('[data-testid="comment-form-open"]').element)
    await view.get('[data-testid="comment-form-open"]').trigger('click')
    expect((view.get('textarea').element as HTMLTextAreaElement).value).toBe('Потом')
  })

  it('opened by the page itself, waits in the page until its field is pressed', async () => {
    view = mountTree({}, true)
    await nextTick()
    expect(view.find('textarea').exists()).toBe(true)
    expect(pinned.value).toBeNull()
    view.get('textarea').element.focus()
    await nextTick()
    expect(pinned.value).toBe('post')
  })

  it('keeps «Ответить» under the comment: a press on it goes back to the field', async () => {
    view = mountTree()
    await reply('1').trigger('click')
    await nextTick()
    expect(pinned.value).toBe('1')
    ;(document.activeElement as HTMLElement).blur()
    await reply('1').trigger('click')
    expect(document.activeElement).toBe(item('1').get('textarea').element)
  })

  it('gives its place to another reply: a drafted text closes, attachments wait in the page', async () => {
    view = mountTree()
    await reply('1').trigger('click')
    await item('1').get('textarea').setValue('Начато')
    await reply('2').trigger('click')
    await nextTick()
    expect(pinned.value).toBe('2')
    expect(item('1').find('textarea').exists()).toBe(false)

    const input = item('2').get('[data-testid="comment-form-video-input"]')
    Object.defineProperty(input.element, 'files', { value: [new File(['v'], 'v.mp4')], configurable: true })
    await input.trigger('change')
    await reply('1').trigger('click')
    await nextTick()
    expect(pinned.value).toBe('1')
    expect((item('1').get('textarea').element as HTMLTextAreaElement).value).toBe('Начато')
    expect(item('2').find('[data-testid="comment-form-attachment"]').exists()).toBe(true)
  })

  it('stands in the page from 640 px up and is pinned again below, the field being the same', async () => {
    view = mountTree()
    await reply('1').trigger('click')
    const field = item('1').get('textarea').element
    await resize(false)
    expect(pinned.value).toBeNull()
    expect(item('1').find('[data-testid="comment-form-title"]').exists()).toBe(false)
    expect(item('1').get('textarea').element).toBe(field)
    await resize(true)
    expect(pinned.value).toBe('1')
    expect(item('1').get('textarea').element).toBe(field)
    expect(document.activeElement).toBe(field)
  })

  it('a reply that failed does not take the place of the form being written in', async () => {
    view = mountTree()
    await reply('1').trigger('click')
    await item('1').get('textarea').setValue('Пишу')
    await view.setProps({ failures: { '2': { text: 'Не ушло', message: 'Сбой' } } })
    await nextTick()
    expect(pinned.value).toBe('1')
    expect(document.activeElement).toBe(item('1').get('textarea').element)
    expect((item('2').get('textarea').element as HTMLTextAreaElement).value).toBe('Не ушло')
  })
})
