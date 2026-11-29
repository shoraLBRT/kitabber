import type { API, BlockAPI } from '@editorjs/editorjs'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import CodeBlock from '../../components/post/CodeBlock.vue'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { isEmptyDocument, toEditorData, toPostDocument } from '../../editor/document'
import { CodeTool, type CodeData } from '../../editor/code'
import { codeLanguages, codeMaxLength } from '../../utils/code-languages'
import { highlightCode } from '../../utils/highlight'
import { viewBlocks } from '../../utils/post-blocks'

// E05-15, ADR-0145: the «Код» block — plain text kept exactly as typed (indentation, spaces, tabs), a language of the
// allow list; on the post page the code is escaped text first and is highlighted only once on screen.

const indented = 'def f(x):\n    if x:\n\t\treturn  x   \n\n    return None'

function tool(data: Partial<CodeData> = {}, readOnly = false) {
  const dispatchChange = vi.fn()
  const instance = new CodeTool({
    data,
    api: {} as API,
    block: { id: 'c1', dispatchChange } as unknown as BlockAPI,
    readOnly,
    config: {},
  })
  const element = instance.render()
  const input = element.querySelector<HTMLTextAreaElement>('[data-testid="code-input"]')!
  const select = element.querySelector<HTMLSelectElement>('[data-testid="code-language-select"]')!
  return { instance, element, input, select, dispatchChange }
}

describe('CodeTool: the editor block', () => {
  it('starts empty, in plain code, with every language of the list to pick', () => {
    const { instance, input, select } = tool()

    expect(input.value).toBe('')
    expect(input.placeholder).toBe('Вставьте или напишите код')
    expect(input.wrap).toBe('off')
    expect(input.maxLength).toBe(codeMaxLength)
    expect(Number(input.rows)).toBe(3)
    expect([...select.options].map((option) => option.value)).toEqual([...codeLanguages])
    expect(select.selectedOptions[0]!.textContent).toBe('Без подсветки')
    expect(instance.save()).toEqual({ code: '', language: 'plain' })
  })

  it('keeps indentation, spaces, tabs and blank lines as typed, and grows with its lines', () => {
    const { instance, input } = tool({ code: indented, language: 'python' })

    expect(Number(input.rows)).toBe(5)
    expect(instance.save()).toEqual({ code: indented, language: 'python' })
  })

  it('takes markup as text', () => {
    const { instance, input } = tool()
    input.value = '<b>не жирный</b> &amp;'
    input.dispatchEvent(new Event('input'))

    expect(instance.save().code).toBe('<b>не жирный</b> &amp;')
  })

  it('reports a change of the language', () => {
    const { instance, select, dispatchChange } = tool({ code: 'x' })
    select.value = 'rust'
    select.dispatchEvent(new Event('change'))

    expect(dispatchChange).toHaveBeenCalledOnce()
    expect(instance.save().language).toBe('rust')
  })

  it('types a tab on Tab, and lets the focus move on after Escape', () => {
    const { instance, input } = tool({ code: 'ab' })
    input.setSelectionRange(1, 1)
    const tab = new KeyboardEvent('keydown', { key: 'Tab', cancelable: true, bubbles: true })
    input.dispatchEvent(tab)

    expect(tab.defaultPrevented).toBe(true)
    expect(instance.save().code).toBe('a\tb')

    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
    const next = new KeyboardEvent('keydown', { key: 'Tab', cancelable: true, bubbles: true })
    input.dispatchEvent(next)
    expect(next.defaultPrevented).toBe(false)
    expect(instance.save().code).toBe('a\tb')
  })

  it('keeps Enter and a paste inside the field from Editor.js', () => {
    const { element, input } = tool({ code: 'x' })
    const outside = vi.fn()
    element.addEventListener('keydown', outside)
    element.addEventListener('paste', outside)
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
    input.dispatchEvent(new Event('paste', { bubbles: true }))

    expect(outside).not.toHaveBeenCalled()
  })

  it('cannot be changed in read-only mode', () => {
    const { input, select } = tool({ code: 'x', language: 'go' }, true)

    expect(input.readOnly).toBe(true)
    expect(select.disabled).toBe(true)
  })
})

describe('the code block in the document', () => {
  it('goes to the server as plain text with its language, line ends as \\n', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'c1', type: 'code', data: { code: indented, language: 'python' } },
        { id: 'c2', type: 'code', data: { code: 'a\r\nb\rc', language: 'cobol' } },
        { id: 'c3', type: 'code', data: { code: ' \n\t ', language: 'go' } },
        { id: 'c4', type: 'code', data: {} },
      ],
    })

    expect(document.blocks).toEqual([
      { id: 'c1', type: 'code', data: { code: indented, language: 'python' } },
      { id: 'c2', type: 'code', data: { code: 'a\nb\nc', language: 'plain' } },
    ])
    expect(toEditorData(document).blocks[0]).toEqual({
      id: 'c1',
      type: 'code',
      data: { code: indented, language: 'python' },
    })
    expect(isEmptyDocument(document)).toBe(false)
  })

  it('is read for drawing as text, a language off the list as plain', () => {
    expect(
      viewBlocks({
        version: 1,
        blocks: [
          { id: 'c1', type: 'code', data: { code: '<i>x</i>', language: 'json' } },
          { id: 'c2', type: 'code', data: { code: 'y', language: 'cobol' } },
          { id: 'c3', type: 'code', data: { language: 'go' } },
        ],
      }),
    ).toEqual([
      { kind: 'code', key: 'c1', code: '<i>x</i>', language: 'json' },
      { kind: 'code', key: 'c2', code: 'y', language: 'plain' },
      { kind: 'unknown', key: 'c3', type: 'code' },
    ])
  })
})

describe('highlightCode', () => {
  it('escapes the code and marks its tokens with classes, never styles', () => {
    const html = highlightCode('const a = "<b>"; // x', 'javascript')!

    expect(html).toContain('<span class="hljs-keyword">const</span>')
    expect(html).toContain('&lt;b&gt;')
    expect(html).not.toContain('<b>')
    expect(html).not.toContain('style=')
  })

  it('leaves plain code alone', () => {
    expect(highlightCode('x', 'plain')).toBeNull()
  })

  it('knows every language of the list', () => {
    for (const language of codeLanguages.filter((language) => language !== 'plain')) {
      expect(highlightCode('x', language), language).not.toBeNull()
    }
  })
})

/** An IntersectionObserver the test tells when the block comes on screen. */
function stubObserver() {
  const observers: { callback: IntersectionObserverCallback; disconnected: boolean }[] = []
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      private readonly entry: { callback: IntersectionObserverCallback; disconnected: boolean }
      constructor(callback: IntersectionObserverCallback) {
        this.entry = { callback, disconnected: false }
        observers.push(this.entry)
      }
      observe() {}
      disconnect() {
        this.entry.disconnected = true
      }
    },
  )
  return {
    observers,
    show: () =>
      observers.forEach((observer) =>
        observer.callback(
          [{ isIntersecting: true } as IntersectionObserverEntry],
          {} as IntersectionObserver,
        ),
      ),
  }
}

describe('CodeBlock: the code on the post page', () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    vi.useRealTimers()
  })

  it('is drawn on the server as escaped plain text with its spaces and tabs', async () => {
    const rendered = await renderToString(
      createSSRApp({
        render: () =>
          h(PostBlocks, {
            document: {
              version: 1,
              blocks: [
                {
                  id: 'c1',
                  type: 'code',
                  data: { code: `<script>x</script>\n${indented}`, language: 'python' },
                },
              ],
            },
          }),
      }),
    )
    const html = rendered.replace(/ data-v-[a-f0-9]+/g, '')

    expect(html).toContain('data-highlight="pending"')
    expect(html).toContain(
      '<code class="code-block__code" data-testid="code-text">&lt;script&gt;x&lt;/script&gt;\ndef f(x):\n    if x:\n\t\treturn  x   \n\n    return None</code>',
    )
    expect(html).not.toContain('<script>')
    expect(html).toContain('>Python<')
    expect(html).toContain('>Копировать<')
  })

  it('loads the highlighter only once the block is on screen', async () => {
    const { observers, show } = stubObserver()
    const wrapper = mount(CodeBlock, { props: { code: 'const a = 1', language: 'javascript' } })
    await flushPromises()

    expect(wrapper.attributes('data-highlight')).toBe('pending')
    expect(wrapper.find('.hljs-keyword').exists()).toBe(false)
    expect(observers).toHaveLength(1)

    show()
    await vi.waitFor(() => expect(wrapper.attributes('data-highlight')).toBe('done'))
    expect(wrapper.find('.hljs-keyword').text()).toBe('const')
    expect(wrapper.get('[data-testid="code-text"]').text()).toBe('const a = 1')
    expect(observers[0]!.disconnected).toBe(true)
  })

  it('never loads anything for plain code', async () => {
    const { observers } = stubObserver()
    const wrapper = mount(CodeBlock, { props: { code: 'x  y', language: 'plain' } })
    await flushPromises()

    expect(wrapper.attributes('data-highlight')).toBe('none')
    expect(observers).toHaveLength(0)
    expect(wrapper.get('[data-testid="code-language"]').text()).toBe('Код')
  })

  it('copies the code as it is and says so, or says it could not', async () => {
    vi.useFakeTimers()
    const writeText = vi.fn().mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error('denied'))
    vi.stubGlobal('navigator', { clipboard: { writeText } })
    const wrapper = mount(CodeBlock, { props: { code: indented, language: 'plain' } })
    const status = () => wrapper.get('[data-testid="code-copy-status"]').text()

    await wrapper.get('[data-testid="code-copy"]').trigger('click')
    await flushPromises()
    expect(writeText).toHaveBeenCalledWith(indented)
    expect(status()).toBe('Скопировано')

    vi.advanceTimersByTime(2000)
    await flushPromises()
    expect(status()).toBe('')

    await wrapper.get('[data-testid="code-copy"]').trigger('click')
    await flushPromises()
    expect(status()).toBe('Не удалось скопировать')
  })
})
