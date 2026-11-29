import type { BlockToolConstructorOptions } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { createSSRApp, h } from 'vue'
import { renderToString } from 'vue/server-renderer'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { toEditorData, toPostDocument } from '../../editor/document'
import { CalloutTool, notePlaceholders, SpoilerTool, WarningTool, type NoteData } from '../../editor/note'
import { viewBlocks } from '../../utils/post-blocks'

// E05-17, ADR-0147: «Врезка», «Предупреждение» and «Спойлер» — one text in inline HTML in a box of its kind; on the
// post page the spoiler's text is not in the DOM (so not found by find-in-page) until the reader opens it.

const tools = { callout: CalloutTool, warning: WarningTool, spoiler: SpoilerTool } as const
type Kind = keyof typeof tools
const kinds = Object.keys(tools) as Kind[]

function setup(kind: Kind, data: Partial<NoteData>, readOnly = false) {
  const api = {
    blocks: { insert: vi.fn(), getBlockIndex: vi.fn(() => 2), getCurrentBlockIndex: vi.fn(() => 2) },
    caret: { setToBlock: vi.fn() },
    toolbar: { open: vi.fn() },
  }
  const tool = new tools[kind]({
    data,
    api,
    block: { id: 'n1' },
    readOnly,
  } as unknown as BlockToolConstructorOptions<Partial<NoteData>>)
  const holder = document.createElement('div')
  holder.append(tool.render())
  document.body.append(holder)
  const field = holder.querySelector<HTMLElement>('.ce-note__text')!
  const press = (options: KeyboardEventInit = {}) => {
    const event = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true, ...options })
    field.dispatchEvent(event)
    return event
  }
  return { api, tool, holder, field, press, save: () => tool.save(holder.firstElementChild as HTMLElement) }
}

const doc = (type: string, text: string) => ({ version: 1, blocks: [{ id: 'n1', type, data: { text } }] })

afterEach(() => {
  document.body.innerHTML = ''
})

describe('note tools', () => {
  it('goes on with a text block after the box on Enter and leaves Shift+Enter to the browser', () => {
    const { api, press } = setup('callout', { text: 'Текст' })
    expect(press({ shiftKey: true }).defaultPrevented).toBe(false)
    expect(api.blocks.insert).not.toHaveBeenCalled()

    expect(press().defaultPrevented).toBe(true)
    expect(api.blocks.insert).toHaveBeenCalledWith('paragraph', { text: '' }, undefined, 3, true)
    expect(api.caret.setToBlock).toHaveBeenCalledWith(3, 'start')
    expect(api.toolbar.open).toHaveBeenCalled()
  })

  it('offer «Врезка», «Предупреждение» and «Спойлер» in the block menu with an icon', () => {
    expect(kinds.map((kind) => (tools[kind].toolbox as { title: string }).title)).toEqual([
      'Callout',
      'Warning',
      'Spoiler',
    ])
    for (const kind of kinds) expect((tools[kind].toolbox as { icon: string }).icon).toContain('<svg')
  })

  it.each(kinds)('renders the %s as an editable field with its placeholder and keeps the markup', (kind) => {
    const { holder, field, save } = setup(kind, { text: '<b>Жирно</b> и <i>курсив</i>' })
    expect(holder.firstElementChild?.classList.contains(`ce-note--${kind}`)).toBe(true)
    expect(field.contentEditable).toBe('true')
    expect(field.dataset.placeholder).toBe(notePlaceholders[kind])
    expect(save()).toEqual({ text: '<b>Жирно</b> и <i>курсив</i>' })
  })

  it('shows the spoiler text in the editor and is read-only when asked', () => {
    const { field } = setup('spoiler', { text: 'Тайна' }, true)
    expect(field.textContent).toBe('Тайна')
    expect(field.contentEditable).toBe('false')
  })

  it('saves a field left with only a line break as empty', () => {
    const { field, save } = setup('callout', {})
    field.innerHTML = '<br>&nbsp;'
    expect(save()).toEqual({ text: '' })
  })

  it('merges the next block into its text', () => {
    const { tool, field } = setup('warning', { text: 'Раз' })
    tool.merge({ text: ' <b>два</b>' })
    expect(field.innerHTML).toBe('Раз<b>два</b>')
  })

  it('converts to and from text by its one field', () => {
    for (const kind of kinds) expect(tools[kind].conversionConfig).toEqual({ export: 'text', import: 'text' })
  })
})

describe('note document', () => {
  it.each(kinds)('writes the %s as { text } cleaned like a paragraph, and reads it back', (kind) => {
    const document = toPostDocument({
      blocks: [{ id: 'n1', type: kind, data: { text: '<b>да</b><script>x</script><span>нет</span>' } }],
    })
    expect(document.blocks).toEqual([{ id: 'n1', type: kind, data: { text: '<b>да</b>нет' } }])
    expect(toEditorData(document).blocks[0]).toEqual({ id: 'n1', type: kind, data: { text: '<b>да</b>нет' } })
  })

  it('leaves an empty box out of the document', () => {
    const document = toPostDocument({ blocks: [{ id: 'n1', type: 'spoiler', data: { text: '<br>' } }] })
    expect(document.blocks).toEqual([])
  })

  it('reads the boxes for the post page and draws a broken one as unknown', () => {
    expect(viewBlocks(doc('warning', 'Осторожно'))).toEqual([
      { kind: 'note', key: 'n1', note: 'warning', html: 'Осторожно' },
    ])
    expect(viewBlocks({ version: 1, blocks: [{ id: 'n1', type: 'callout', data: { text: 1 } }] })).toEqual([
      { kind: 'unknown', key: 'n1', type: 'callout' },
    ])
  })
})

describe('note on the post page', () => {
  it.each(['callout', 'warning'] as const)(
    'draws the %s as a labelled aside with an icon and the text',
    (kind) => {
      const wrapper = mount(PostBlocks, { props: { document: doc(kind, 'Текст <b>важно</b>') } })
      const aside = wrapper.get(`[data-testid="post-block-${kind}"]`)
      expect(aside.element.tagName).toBe('ASIDE')
      expect(aside.attributes('aria-label')).toBe(kind === 'callout' ? 'Врезка' : 'Предупреждение')
      expect(aside.find('svg[aria-hidden="true"]').exists()).toBe(true)
      expect(aside.get('.note__text').html()).toContain('<b>важно</b>')
    },
  )

  it('keeps the spoiler text out of the DOM until the button is pressed, and hides it again', async () => {
    const wrapper = mount(PostBlocks, { props: { document: doc('spoiler', 'Убийца — <b>садовник</b>') } })
    const toggle = wrapper.get('[data-testid="spoiler-toggle"]')
    expect(toggle.element.tagName).toBe('BUTTON')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(toggle.text()).toBe('Показать спойлер')
    expect(wrapper.text()).not.toContain('садовник')
    expect(wrapper.html()).not.toContain('садовник')

    await toggle.trigger('click')
    expect(toggle.attributes('aria-expanded')).toBe('true')
    expect(toggle.text()).toBe('Скрыть спойлер')
    const text = wrapper.get('[data-testid="spoiler-text"]')
    expect(text.html()).toContain('<b>садовник</b>')
    expect(toggle.attributes('aria-controls')).toBe(text.element.parentElement!.id)

    await toggle.trigger('click')
    expect(toggle.attributes('aria-expanded')).toBe('false')
    expect(wrapper.html()).not.toContain('садовник')
  })

  it('draws a closed spoiler on the server, without its text', async () => {
    const rendered = await renderToString(
      createSSRApp({ render: () => h(PostBlocks, { document: doc('spoiler', 'Убийца — садовник') }) }),
    )
    expect(rendered).toContain('aria-expanded="false"')
    expect(rendered).not.toContain('садовник')
  })

  it('keeps the spoiler closed in a feed card', () => {
    const wrapper = mount(PostBlocks, { props: { document: doc('spoiler', 'Тайна'), feed: true } })
    expect(wrapper.get('[data-testid="spoiler-toggle"]').attributes('aria-expanded')).toBe('false')
    expect(wrapper.text()).not.toContain('Тайна')
  })
})
