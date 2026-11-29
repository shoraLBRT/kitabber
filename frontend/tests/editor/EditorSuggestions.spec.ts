import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import EditorSuggestions from '../../components/editor/EditorSuggestions.vue'
import type { BlogSuggestion, SuggestionsApi, TagSuggestion } from '../../api/editor-suggestions'

// E05-21, ADR-0148: `@` and `#` in the editor's text open the suggestion after a pause in typing; it is navigated
// with the keyboard and a pick writes a mention with the blog's id, or the tag as text.
const anna: BlogSuggestion = {
  kind: 'blog',
  id: '0198c0de-1111-7222-8333-944455556666',
  label: '@Анна',
  nickname: 'anna',
}
const boris: BlogSuggestion = {
  kind: 'blog',
  id: '0198c0de-2222-7222-8333-944455556666',
  label: '@Борис',
  nickname: null,
}
const cinema: TagSuggestion = { kind: 'tag', name: 'кино', posts: 12 }

let holder: HTMLElement
let block: HTMLElement

function api(overrides: Partial<SuggestionsApi> = {}): SuggestionsApi {
  return {
    blogs: vi.fn(async () => [anna, boris]),
    tags: vi.fn(async () => [cinema]),
    ...overrides,
  }
}

/** Types `text` into the block: its text node holds it and the caret is at its end. */
function type(text: string) {
  block.textContent = text
  const node = block.firstChild as Text
  const range = document.createRange()
  range.setStart(node, text.length)
  range.collapse(true)
  window.getSelection()!.removeAllRanges()
  window.getSelection()!.addRange(range)
  block.dispatchEvent(new InputEvent('input', { bubbles: true }))
}

function key(name: string): KeyboardEvent {
  const event = new KeyboardEvent('keydown', { key: name, bubbles: true, cancelable: true })
  block.dispatchEvent(event)
  return event
}

const popup = () => document.querySelector('[data-testid="editor-suggestions"]')
const options = () => Array.from(document.querySelectorAll('[data-testid="editor-suggestion"]'))

function mountWith(source: SuggestionsApi) {
  return mount(EditorSuggestions, { props: { holder, api: source, delay: 250 }, attachTo: document.body })
}

beforeEach(() => {
  vi.useFakeTimers()
  holder = document.createElement('div')
  block = document.createElement('div')
  block.contentEditable = 'true'
  holder.append(block)
  document.body.append(holder)
})

afterEach(() => {
  vi.useRealTimers()
  document.body.innerHTML = ''
})

describe('EditorSuggestions', () => {
  it('asks for blogs once typing pauses and shows «Ищем…» meanwhile', async () => {
    const source = api()
    const wrapper = mountWith(source)
    type('Привет, @а')
    type('Привет, @ан')
    await flushPromises()
    expect(popup()?.getAttribute('data-state')).toBe('loading')
    expect(popup()?.textContent).toContain('Ищем…')
    expect(source.blogs).not.toHaveBeenCalled()

    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
    expect(source.blogs).toHaveBeenCalledExactlyOnceWith('ан')
    expect(options().map((o) => o.textContent)).toEqual(['@Анна@anna', '@Борис'])
    wrapper.unmount()
  })

  it('moves with the arrows and picks with Enter: the mention holds the blog id, before Editor.js hears the key', async () => {
    const wrapper = mountWith(api())
    type('Привет, @ан')
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()

    expect(key('ArrowDown').defaultPrevented).toBe(true)
    await flushPromises()
    expect(options()[1]!.getAttribute('aria-selected')).toBe('true')
    const enter = key('Enter')
    await flushPromises()

    expect(enter.defaultPrevented).toBe(true)
    expect(block.innerHTML).toBe(`Привет, <a data-mention="${boris.id}">@Борис</a>&nbsp;`)
    expect(popup()).toBeNull()
    wrapper.unmount()
  })

  it('writes a picked tag as text, and a click picks too', async () => {
    const source = api()
    const wrapper = mountWith(source)
    type('Про #ки')
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
    expect(source.tags).toHaveBeenCalledWith('ки')

    ;(options()[0] as HTMLElement).click()
    await flushPromises()
    expect(block.textContent).toBe('Про #кино ')
    wrapper.unmount()
  })

  it('closes with Esc and when the text before the caret no longer asks', async () => {
    const wrapper = mountWith(api())
    type('@ан')
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
    key('Escape')
    await flushPromises()
    expect(popup()).toBeNull()

    type('@ан')
    await flushPromises()
    expect(popup()).not.toBeNull()
    type('@ан ')
    await flushPromises()
    expect(popup()).toBeNull()
    // Without the list, Enter is the editor's.
    expect(key('Enter').defaultPrevented).toBe(false)
    wrapper.unmount()
  })

  it('says when nothing is found and when the suggestion failed', async () => {
    const wrapper = mountWith(api({ blogs: vi.fn(async () => []), tags: vi.fn(async () => null) }))
    type('@никто')
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
    expect(popup()?.getAttribute('data-state')).toBe('empty')
    expect(popup()?.textContent).toContain('Ничего не нашлось')

    type('#тег')
    await vi.advanceTimersByTimeAsync(250)
    await flushPromises()
    expect(popup()?.getAttribute('data-state')).toBe('error')
    expect(popup()?.textContent).toContain('Не удалось загрузить подсказки')
    wrapper.unmount()
  })
})
