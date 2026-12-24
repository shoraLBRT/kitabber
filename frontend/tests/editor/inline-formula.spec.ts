import type { API } from '@editorjs/editorjs'
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import EditorFormulaPanel from '../../components/editor/EditorFormulaPanel.vue'
import { placeCaret } from '../../editor/caret'
import { toPostDocument } from '../../editor/document'
import { cleanInline, cleanPastedHtml } from '../../editor/inline'
import {
  fitsFormulas,
  formulaEditEvent,
  InlineFormulaTool,
  watchFormulas,
  type DrawFormulas,
} from '../../editor/inline-formula'
import { inlineFormulaMaxLength, inlineFormulasMaxCount } from '../../utils/formula'
import { renderFormula } from '../../utils/formula-render'

// E05-26b, ADR-0151: a formula in the line of a text in the editor — made from the selection, drawn in its shadow root
// by the site's server, edited in its panel; the document keeps only the source.

const onServer: DrawFormulas = (sources) =>
  Promise.resolve(sources.map((source) => renderFormula(source, { inline: true })))
const stored = (source: string) => `<span data-formula="">${source}</span>`

let holder: HTMLElement
let text: HTMLElement
let stop = () => {}

beforeEach(() => {
  holder = document.createElement('div')
  text = document.createElement('div')
  text.contentEditable = 'true'
  holder.append(text)
  document.body.append(holder)
})

afterEach(() => {
  stop()
  stop = () => {}
  holder.remove()
  vi.useRealTimers()
})

const chip = () => text.querySelector<HTMLElement>('span[data-formula]')!

describe('cleaning', () => {
  it.each([
    [stored('x^2'), stored('x^2')],
    // As the editor holds it: the source in the attribute too, and what makes it a button.
    ['<span data-formula="x &lt; y" contenteditable="false" title="t">x &lt; y</span>', stored('x &lt; y')],
    [`<b>a ${stored('x')}${stored('y')}</b>`, `<b>a ${stored('x')}${stored('y')}</b>`],
    [`a${stored(' ')}b`, 'ab'],
    ['<span data-formula=""><b>x</b><script>y</script></span>', stored('xy')],
    ['<span>x</span>', 'x'],
  ])('cleans %s', (html, expected) => {
    expect(cleanInline(html)).toBe(expected)
    expect(cleanInline(expected)).toBe(expected)
  })

  it('leaves a source over the limit as text', () => {
    const long = 'x'.repeat(inlineFormulaMaxLength + 1)
    expect(cleanInline(stored(long))).toBe(long)
  })

  it('takes a formula copied from the editor or from a post', () => {
    const math = '<span class="katex"><math><mi>x</mi></math></span>'
    expect(cleanPastedHtml(`<p>a <span data-formula="x^2">${math}</span> b</p>`)).toBe(
      `<p>a ${stored('x^2')} b</p>`,
    )
    expect(cleanPastedHtml('<p><code data-formula="\\frac{">\\frac{</code></p>')).toBe(
      `<p>${stored('\\frac{')}</p>`,
    )
  })
})

describe('watchFormulas', () => {
  it('draws every formula, asking once for each source, and leaves the text as it was', async () => {
    text.innerHTML = `a ${stored('x^2')} ${stored('x^2')} ${stored('y')}`
    const draw = vi.fn(onServer)
    stop = watchFormulas(holder, draw)
    await flushPromises()

    expect(draw).toHaveBeenCalledExactlyOnceWith(['x^2', 'y'])
    expect(chip().shadowRoot!.querySelector('msup')).not.toBeNull()
    expect(chip().contentEditable).toBe('false')
    expect(chip().getAttribute('aria-label')).toBe('Формула: x^2')
    expect(cleanInline(text.innerHTML)).toBe(`a ${stored('x^2')} ${stored('x^2')} ${stored('y')}`)
  })

  it('shows the source and KaTeX’s message for a source in error', async () => {
    text.innerHTML = stored('\\frac{1')
    stop = watchFormulas(holder, onServer)
    await flushPromises()

    expect(chip().dataset.state).toBe('error')
    expect(chip().title).toContain('Ошибка в формуле')
    expect(chip().shadowRoot!.querySelector('slot')).not.toBeNull()
  })

  it('draws what appears later: an undo, a paste', async () => {
    stop = watchFormulas(holder, onServer)
    text.innerHTML = stored('z')
    await flushPromises()
    await new Promise((resolve) => setTimeout(resolve))

    expect(chip().dataset.state).toBe('drawn')
  })
})

describe('InlineFormulaTool', () => {
  function surround(from: Node, start: number, to: Node, end: number) {
    const opened = vi.fn()
    holder.addEventListener(formulaEditEvent, opened)
    const range = document.createRange()
    range.setStart(from, start)
    range.setEnd(to, end)
    const api = { inlineToolbar: { close: vi.fn() } } as unknown as API
    new InlineFormulaTool({ api } as never).surround(range)
    return opened
  }

  it('turns the selected text into a formula and opens its field', () => {
    text.textContent = 'пусть x^2 верно'
    const opened = surround(text.firstChild!, 6, text.firstChild!, 9)

    expect(cleanInline(text.innerHTML)).toBe(`пусть ${stored('x^2')} верно`)
    expect(opened).toHaveBeenCalledOnce()
    expect(opened.mock.calls[0]![0].target).toBe(chip())
  })

  it('keeps a selection with a link and puts an empty formula after it', () => {
    text.innerHTML = 'a <a href="https://example.test/">b</a> c'
    surround(text, 0, text, text.childNodes.length)

    expect(text.querySelector('a')).not.toBeNull()
    expect(chip().textContent).toBe('')
  })

  it('opens a formula already selected', () => {
    text.innerHTML = `a ${stored('x')} b`
    const opened = surround(text, 1, text, 2)

    expect(opened.mock.calls[0]![0].target).toBe(chip())
    expect(text.querySelectorAll('span[data-formula]')).toHaveLength(1)
  })
})

describe('EditorFormulaPanel', () => {
  async function open(source: string) {
    text.innerHTML = `a ${stored(source)} b`
    const wrapper = mount(EditorFormulaPanel, { props: { holder, draw: onServer }, attachTo: document.body })
    chip().dispatchEvent(new CustomEvent(formulaEditEvent, { bubbles: true }))
    await flushPromises()
    return wrapper
  }

  it('shows the drawing while typing and the error of a source that does not parse', async () => {
    vi.useFakeTimers()
    const wrapper = await open('x^2')
    const input = wrapper.get<HTMLInputElement>('[data-testid="formula-panel-input"]')
    expect(input.element.value).toBe('x^2')
    expect(wrapper.find('[data-testid="formula-panel-preview"] msup').exists()).toBe(true)

    await input.setValue('\\frac{1}{')
    await vi.advanceTimersByTimeAsync(300)
    expect(wrapper.get('[data-testid="formula-panel-error"]').text()).toContain('Ошибка в формуле')
    expect(input.attributes('aria-invalid')).toBe('true')
    wrapper.unmount()
  })

  it('keeps the source by Enter, drops it by Esc, removes an empty formula', async () => {
    let wrapper = await open('x')
    await wrapper.get('input').setValue('  y ')
    await wrapper.get('input').trigger('keydown', { key: 'Enter' })
    expect(cleanInline(text.innerHTML)).toBe(`a ${stored('y')} b`)
    expect(wrapper.find('[data-testid="formula-panel"]').exists()).toBe(false)
    wrapper.unmount()

    wrapper = await open('x')
    await wrapper.get('input').setValue('y')
    await wrapper.get('input').trigger('keydown', { key: 'Escape' })
    expect(cleanInline(text.innerHTML)).toBe(`a ${stored('x')} b`)
    wrapper.unmount()

    wrapper = await open('x')
    await wrapper.get('input').setValue('')
    document.body.dispatchEvent(new Event('pointerdown', { bubbles: true }))
    expect(cleanInline(text.innerHTML)).toBe('a  b')
    wrapper.unmount()
  })

  it('turns a formula over the limit of a post back into text', async () => {
    const wrapper = await open('x')
    const more = document.createElement('div')
    more.innerHTML = stored('y').repeat(inlineFormulasMaxCount)
    holder.append(more)
    expect(fitsFormulas(holder, chip(), 'x')).toBe(false)
    await wrapper.get('[data-testid="formula-panel-done"]').trigger('click')

    expect(text.textContent).toBe('a x b')
    expect(chip()).toBeNull()
    wrapper.unmount()
  })
})

describe('the document', () => {
  it('keeps the source alone', () => {
    const saved = toPostDocument({
      blocks: [
        {
          id: 'p',
          type: 'paragraph',
          data: { text: 'a <span data-formula="x">x</span>', formulas: { x: '<math>' } },
        },
      ],
    })
    expect(saved.blocks[0]!.data).toEqual({ text: `a ${stored('x')}` })
  })

  it('puts the caret beside a formula, never into its source', () => {
    text.innerHTML = `ab${stored('x^2')}cd`
    placeCaret(text, 4)
    const { anchorNode, anchorOffset } = window.getSelection()!

    expect([anchorNode, anchorOffset]).toEqual([text, 2])
  })
})
