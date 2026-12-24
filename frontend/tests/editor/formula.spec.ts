import type { API, BlockAPI } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import FormulaBlock from '../../components/post/FormulaBlock.vue'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { isEmptyDocument, toEditorData, toPostDocument } from '../../editor/document'
import { FormulaTool, formulaPreviewDelay, type FormulaData } from '../../editor/formula'
import { formulaMaxLength, formulasMaxTotal } from '../../utils/formula'
import { renderDocumentFormulas, renderFormula } from '../../utils/formula-render'
import { viewBlocks } from '../../utils/post-blocks'

// E05-26, ADR-0151: the «Формула» block — LaTeX source as plain text with a live preview in the editor; the site's
// server draws it to MathML, so the post page shows it with no script; an error is shown to the author.

// The preview asks the site's server (server/routes/bff/formula.post.ts), which draws with renderFormula.
const onServer = (latex: string) => Promise.resolve(renderFormula(latex))

function tool(data: Partial<FormulaData> = {}, readOnly = false, render = onServer) {
  const instance = new FormulaTool({
    data,
    api: {} as API,
    block: { id: 'f1', dispatchChange: vi.fn() } as unknown as BlockAPI,
    readOnly,
    config: { render },
  })
  const element = instance.render()
  const input = element.querySelector<HTMLTextAreaElement>('[data-testid="formula-input"]')!
  const preview = element.querySelector<HTMLElement>('[data-testid="formula-preview"]')!
  const error = element.querySelector<HTMLElement>('[data-testid="formula-error"]')!
  return { instance, element, input, preview, error }
}

function type(input: HTMLTextAreaElement, value: string) {
  input.value = value
  input.dispatchEvent(new Event('input'))
}

afterEach(() => {
  vi.useRealTimers()
})

describe('FormulaTool: the editor block', () => {
  it('starts empty, with the place of the preview and no error', async () => {
    const { instance, input, preview, error } = tool()
    await instance.previewReady

    expect(input.value).toBe('')
    expect(input.placeholder).toBe('Формула в LaTeX, например E = mc^2')
    expect(input.maxLength).toBe(formulaMaxLength)
    expect(preview.dataset.state).toBe('empty')
    expect(preview.textContent).toBe('Здесь появится формула')
    expect(error.hidden).toBe(true)
    expect(instance.save()).toEqual({ latex: '' })
  })

  it('draws the saved formula at once', async () => {
    const { instance, preview } = tool({ latex: 'E = mc^2' })
    await instance.previewReady

    expect(preview.dataset.state).toBe('drawn')
    expect(preview.querySelector('math')).not.toBeNull()
    expect(preview.querySelector('annotation')?.textContent).toBe('E = mc^2')
  })

  it('draws the preview again once the author pauses typing', async () => {
    vi.useFakeTimers()
    const { instance, input, preview } = tool({ latex: 'a' })
    await instance.previewReady

    type(input, '\\frac{a}{b}')
    type(input, '\\frac{a}{b} + c')
    expect(preview.querySelector('annotation')?.textContent).toBe('a')

    await vi.advanceTimersByTimeAsync(formulaPreviewDelay)
    await instance.previewReady
    expect(preview.querySelector('mfrac')).not.toBeNull()
    expect(preview.querySelector('annotation')?.textContent).toBe('\\frac{a}{b} + c')
  })

  it('shows a syntax error to the author and keeps the last drawing faded', async () => {
    vi.useFakeTimers()
    const { instance, input, preview, error } = tool({ latex: 'x^2' })
    await instance.previewReady

    type(input, 'x^{2')
    await vi.advanceTimersByTimeAsync(formulaPreviewDelay)
    await instance.previewReady

    expect(error.hidden).toBe(false)
    expect(error.getAttribute('role')).toBe('status')
    expect(error.textContent).toMatch(/^Ошибка в формуле: Expected '}', got 'EOF'/)
    expect(input.getAttribute('aria-invalid')).toBe('true')
    expect(preview.dataset.state).toBe('stale')
    expect(preview.querySelector('annotation')?.textContent).toBe('x^2')

    type(input, 'x^{2}')
    await vi.advanceTimersByTimeAsync(formulaPreviewDelay)
    await instance.previewReady
    expect(error.hidden).toBe(true)
    expect(input.hasAttribute('aria-invalid')).toBe(false)
    expect(preview.dataset.state).toBe('drawn')
  })

  it('names a refused command as an error rather than drawing it', async () => {
    const { instance, error, preview } = tool({ latex: '\\href{https://example.com}{x}' })
    await instance.previewReady

    expect(error.textContent).toBe('Ошибка в формуле: \\href is not allowed')
    expect(preview.querySelector('a, [href]')).toBeNull()
  })

  it('says so when the formulas of the post are over its limits, until another one goes', async () => {
    vi.useFakeTimers()
    const editor = document.createElement('div')
    editor.className = 'codex-editor'
    const most = Array.from({ length: formulasMaxTotal / formulaMaxLength }, () =>
      tool({ latex: 'x'.repeat(formulaMaxLength) }),
    )
    const last = tool({ latex: 'y' })
    editor.append(...most.map(({ element }) => element), last.element)
    for (const { instance } of [...most, last]) instance.rendered()

    expect(most.every(({ error }) => error.hidden)).toBe(true)
    expect(last.error.textContent).toMatch(
      /^В посте — до 200 блоков «Формула», вместе до 20\s000 символов\. Пока формул больше, пост не сохранится\.$/,
    )
    expect(last.input.getAttribute('aria-invalid')).toBe('true')

    most[0]!.element.remove()
    last.input.dispatchEvent(new Event('focus'))
    await vi.advanceTimersByTimeAsync(formulaPreviewDelay)
    await last.instance.previewReady
    expect(last.error.hidden).toBe(true)
    expect(last.preview.dataset.state).toBe('drawn')
  })

  it('says so when the preview could not be drawn, and drops an answer that came too late', async () => {
    const failing = tool({ latex: 'x' }, false, () => Promise.reject(new Error('offline')))
    await failing.instance.previewReady
    expect(failing.error.textContent).toBe('Не удалось загрузить предпросмотр')

    vi.useFakeTimers()
    let answerFirst: (value: { html: string }) => void = () => {}
    const slow = vi
      .fn<(latex: string) => Promise<{ html: string } | { error: string }>>()
      .mockReturnValueOnce(new Promise((resolve) => (answerFirst = resolve)))
      .mockImplementation(onServer)
    const { instance, input, preview } = tool({ latex: 'a' }, false, slow)
    type(input, 'b')
    await vi.advanceTimersByTimeAsync(formulaPreviewDelay)
    await instance.previewReady
    answerFirst({ html: '<math><mi>a</mi></math>' })
    await Promise.resolve()

    expect(preview.querySelector('annotation')?.textContent).toBe('b')
  })

  it('keeps Enter, Backspace and a paste inside the field, and is read only when asked', () => {
    const { element, input } = tool({ latex: 'x' })
    const outside = vi.fn()
    element.addEventListener('keydown', outside)
    element.addEventListener('paste', outside)
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
    input.dispatchEvent(new KeyboardEvent('keydown', { key: 'Backspace', bubbles: true }))
    input.dispatchEvent(new Event('paste', { bubbles: true }))

    expect(outside).not.toHaveBeenCalled()
    expect(tool({ latex: 'x' }, true).input.readOnly).toBe(true)
  })
})

describe('the formula in the post document', () => {
  it('keeps the source as typed and leaves out an empty formula and the drawing', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'a', type: 'formula', data: { latex: 'a <b\r\nc' } },
        { id: 'b', type: 'formula', data: { latex: '  \n ' } },
        { id: 'c', type: 'formula', data: { latex: 'x', html: '<math></math>' } },
      ],
    })

    expect(document.blocks).toEqual([
      { id: 'a', type: 'formula', data: { latex: 'a <b\nc' } },
      { id: 'c', type: 'formula', data: { latex: 'x' } },
    ])
    expect(isEmptyDocument(document)).toBe(false)
    expect(toEditorData(document).blocks[0]).toEqual({ id: 'a', type: 'formula', data: { latex: 'a <b\nc' } })
  })

  it('cuts the source at the schema limit', () => {
    const document = toPostDocument({
      blocks: [{ id: 'a', type: 'formula', data: { latex: 'x'.repeat(formulaMaxLength + 5) } }],
    })

    expect(document.blocks[0]).toMatchObject({ data: { latex: 'x'.repeat(formulaMaxLength) } })
  })
})

describe('the formula on the post page', () => {
  const body = (latex: string) => ({ version: 1, blocks: [{ id: 'f1', type: 'formula', data: { latex } }] })

  it('comes from the server as MathML, with no script on the page', async () => {
    const document = body('\\sum_{i=1}^n i = \\frac{n(n+1)}{2}')
    expect(renderDocumentFormulas(document)).toBe(true)

    const html = await renderToString(createSSRApp({ render: () => h(PostBlocks, { document }) }))

    expect(html).toContain('data-testid="post-block-formula"')
    expect(html).toContain('<math')
    expect(html).toContain('<mfrac>')
    expect(html).not.toContain('<script')
  })

  it('shows the source as escaped text under a note when it could not be drawn', async () => {
    const document = body('x^{<b>2</b>')
    renderDocumentFormulas(document)
    const [block] = viewBlocks(document)
    expect(block).toMatchObject({ kind: 'formula', html: '' })

    const wrapper = mount(FormulaBlock, { props: { latex: 'x^{<b>2</b>', html: '' } })

    expect(wrapper.attributes('data-formula')).toBe('failed')
    expect(wrapper.text()).toContain('Формулу не удалось показать')
    expect(wrapper.get('[data-testid="formula-source"]').text()).toBe('x^{<b>2</b>')
    expect(wrapper.find('b').exists()).toBe(false)
  })

  it('treats a formula the server did not draw as not drawn', () => {
    expect(viewBlocks(body('x'))).toMatchObject([{ kind: 'formula', latex: 'x', html: '' }])
  })

  it('draws a formula the same in the editor and on the server', () => {
    const drawn = renderFormula('a^2 + b^2 = c^2')

    expect(drawn).toMatchObject({ html: expect.stringContaining('display="block"') })
    expect(renderDocumentFormulas(body('a^2 + b^2 = c^2'))).toBe(true)
  })
})
