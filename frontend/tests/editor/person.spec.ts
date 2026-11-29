import type { BlockToolConstructorOptions } from '@editorjs/editorjs'
import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { toEditorData, toPostDocument } from '../../editor/document'
import { previewOf, type ImageUpload } from '../../editor/image'
import {
  NumberTool,
  numberValueMaxLength,
  personMessages,
  personNameMaxLength,
  PersonTool,
  type NumberData,
  type PersonData,
  type PersonToolConfig,
} from '../../editor/person'
import { viewBlocks } from '../../utils/post-blocks'

// E05-19, ADR-0159: «Персона» — an optional photo, a name in plain text and a caption in inline HTML; «Число» — a short
// value in plain text and a caption. Both pass the server schema (PersonNumberBlockTests) and read right on a phone
// (e2e/person-number.spec.ts).

const photo = '0198c0de-1111-7222-8333-944455556661'

function api() {
  return {
    blocks: { insert: vi.fn(), getBlockIndex: vi.fn(() => 2), getCurrentBlockIndex: vi.fn(() => 2) },
    caret: { setToBlock: vi.fn() },
  }
}

function person(data: Partial<PersonData>, config?: PersonToolConfig, readOnly = false) {
  const editorApi = api()
  const dispatchChange = vi.fn()
  const tool = new PersonTool({
    data,
    api: editorApi,
    block: { id: 'p1', dispatchChange },
    config,
    readOnly,
  } as unknown as BlockToolConstructorOptions<Partial<PersonData>, PersonToolConfig>)
  const element = tool.render()
  document.body.append(element)
  const get = (testid: string) => element.querySelector<HTMLElement>(`[data-testid="${testid}"]`)!
  return {
    api: editorApi,
    tool,
    element,
    dispatchChange,
    name: element.querySelector<HTMLInputElement>('.ce-person__field')!,
    caption: element.querySelector<HTMLElement>('.ce-person__caption')!,
    status: element.querySelector<HTMLElement>('.ce-person__status')!,
    choose: get('person-photo-choose') as HTMLButtonElement,
    remove: get('person-photo-remove') as HTMLButtonElement,
  }
}

function number(data: Partial<NumberData>) {
  const editorApi = api()
  const tool = new NumberTool({
    data,
    api: editorApi,
    block: { id: 'n1', dispatchChange: vi.fn() },
    readOnly: false,
  } as unknown as BlockToolConstructorOptions<Partial<NumberData>>)
  const element = tool.render()
  document.body.append(element)
  return {
    api: editorApi,
    tool,
    value: element.querySelector<HTMLInputElement>('.ce-number__field')!,
    caption: element.querySelector<HTMLElement>('.ce-number__caption')!,
  }
}

const enter = (target: HTMLElement) => {
  const event = new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true })
  target.dispatchEvent(event)
  return event
}

afterEach(() => {
  document.body.innerHTML = ''
})

describe('person tool', () => {
  it('is offered in the block menu as «Person» and «Number» with an icon', () => {
    expect((PersonTool.toolbox as { title: string }).title).toBe('Person')
    expect((NumberTool.toolbox as { title: string }).title).toBe('Number')
    expect((PersonTool.toolbox as { icon: string }).icon).toContain('<svg')
    expect((NumberTool.toolbox as { icon: string }).icon).toContain('<svg')
  })

  it('keeps the name as plain text within its limit and the caption as inline HTML', () => {
    const { tool, name, caption } = person({
      photo,
      name: 'Анна  Петрова',
      caption: 'Главный <b>редактор</b>',
    })
    expect(name.value).toBe('Анна Петрова')
    expect(name.maxLength).toBe(personNameMaxLength)
    expect(name.getAttribute('aria-label')).toBe(personMessages.name)
    expect(caption.contentEditable).toBe('true')
    name.value = '  <b>Анна</b>\tПетрова '
    expect(tool.save()).toEqual({ photo, name: '<b>Анна</b> Петрова', caption: 'Главный <b>редактор</b>' })
  })

  it('goes from the name to the caption and from the caption to a text block after the card', () => {
    const { api: editorApi, name, caption } = person({ name: 'Анна' })
    expect(enter(name).defaultPrevented).toBe(true)
    expect(document.activeElement).toBe(caption)
    expect(editorApi.blocks.insert).not.toHaveBeenCalled()

    expect(enter(caption).defaultPrevented).toBe(true)
    expect(editorApi.blocks.insert).toHaveBeenCalledWith('paragraph', { text: '' }, undefined, 3, true)
    expect(editorApi.caret.setToBlock).toHaveBeenCalledWith(3, 'start')
  })

  it('uploads a picked photo, shows it at once, and removes it again', async () => {
    let finish: (outcome: ImageUpload) => void = () => {}
    const upload = vi.fn(() => new Promise<ImageUpload>((resolve) => (finish = resolve)))
    const { tool, element, choose, remove, status, dispatchChange } = person(
      { name: 'Анна' },
      { upload, preview: () => 'blob:anna' },
    )
    expect(element.dataset.state).toBe('none')
    expect(choose.textContent).toBe(personMessages.choose)
    expect(remove.hidden).toBe(true)

    const file = new File(['png'], 'anna.png', { type: 'image/png' })
    const uploading = tool.uploadFile(file)
    expect(element.dataset.state).toBe('uploading')
    expect(element.querySelector('img')!.getAttribute('src')).toBe('blob:anna')
    expect(status.textContent).toBe(personMessages.uploading)
    finish({ status: 'uploaded', media: photo })
    await uploading

    expect(element.dataset.state).toBe('ready')
    expect(choose.textContent).toBe(personMessages.replace)
    expect(remove.hidden).toBe(false)
    expect(previewOf(photo)).toBe('blob:anna')
    expect(tool.save().photo).toBe(photo)
    expect(dispatchChange).toHaveBeenCalledTimes(1)

    remove.click()
    expect(element.dataset.state).toBe('none')
    expect(tool.save()).toEqual({ photo: '', name: 'Анна', caption: '' })
  })

  it('says why a photo failed and keeps the card without it', async () => {
    const { tool, element, status } = person(
      { name: 'Анна' },
      { upload: async () => ({ status: 'too-large' }), preview: () => 'blob:big' },
    )
    await tool.uploadFile(new File(['x'], 'big.png', { type: 'image/png' }))
    expect(element.dataset.state).toBe('error')
    expect(status.getAttribute('role')).toBe('alert')
    expect(status.textContent).not.toBe('')
    expect(tool.save().photo).toBe('')
  })

  it('is read-only when asked: no photo buttons and fields that cannot be typed into', () => {
    const { element, name, caption } = person({ name: 'Анна' }, undefined, true)
    expect(element.querySelector<HTMLElement>('.ce-person__actions')!.hidden).toBe(true)
    expect(name.readOnly).toBe(true)
    expect(caption.contentEditable).toBe('false')
  })
})

describe('number tool', () => {
  it('keeps a short plain value and goes on from it to the caption and then to a text block', () => {
    const { tool, value, caption, api: editorApi } = number({ value: '42 %', caption: 'рост <i>за год</i>' })
    expect(value.maxLength).toBe(numberValueMaxLength)
    expect(value.getAttribute('aria-label')).toBe(personMessages.value)
    expect(tool.save()).toEqual({ value: '42 %', caption: 'рост <i>за год</i>' })

    expect(enter(value).defaultPrevented).toBe(true)
    expect(document.activeElement).toBe(caption)
    enter(caption)
    expect(editorApi.blocks.insert).toHaveBeenCalledWith('paragraph', { text: '' }, undefined, 3, true)
  })

  it('saves a caption left with only a line break as empty', () => {
    const { tool, caption } = number({ value: '1' })
    caption.innerHTML = '<br>&nbsp;'
    expect(tool.save()).toEqual({ value: '1', caption: '' })
  })
})

describe('person and number document', () => {
  it('writes them in schema form, cleaned, and reads them back', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'p1', type: 'person', data: { photo, name: ' Анна ', caption: '<b>да</b><script>x</script>' } },
        { id: 'n1', type: 'number', data: { value: '42\n%', caption: '<span>рост</span>' } },
      ],
    })
    expect(document.blocks).toEqual([
      { id: 'p1', type: 'person', data: { photo, name: 'Анна', caption: '<b>да</b>' } },
      { id: 'n1', type: 'number', data: { value: '42 %', caption: 'рост' } },
    ])
    expect(toEditorData(document).blocks.map((block) => block.type)).toEqual(['person', 'number'])
  })

  it('leaves a card without a name and a number without a value out of the document', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'p1', type: 'person', data: { photo, name: '  ', caption: 'Редактор' } },
        { id: 'n1', type: 'number', data: { value: '', caption: 'рост' } },
      ],
    })
    expect(document.blocks).toEqual([])
  })

  it('reads them for the post page and draws a broken one as unknown', () => {
    expect(
      viewBlocks({
        version: 1,
        blocks: [
          { id: 'p1', type: 'person', data: { photo: '', name: 'Анна', caption: 'Редактор' } },
          { id: 'n1', type: 'number', data: { value: '42 %', caption: '' } },
          { id: 'n2', type: 'number', data: { value: 42 } },
        ],
      }),
    ).toEqual([
      { kind: 'person', key: 'p1', photo: '', name: 'Анна', caption: 'Редактор' },
      { kind: 'number', key: 'n1', value: '42 %', caption: '' },
      { kind: 'unknown', key: 'n2', type: 'number' },
    ])
  })
})

describe('person and number on the post page', () => {
  const document = (blocks: unknown[]) => ({ version: 1, blocks })

  it('draws the person as a figure named by its caption, with the photo from the post images', () => {
    const wrapper = mount(PostBlocks, {
      props: {
        document: document([
          {
            id: 'p1',
            type: 'person',
            data: { photo, name: 'Анна Петрова', caption: 'Главный <b>редактор</b>' },
          },
        ]),
        images: { [photo]: [{ url: 'https://img.example.test/anna-320.webp', width: 320 }] },
      },
    })
    const figure = wrapper.get('[data-testid="post-block-person"]')
    expect(figure.element.tagName).toBe('FIGURE')
    expect(figure.get('figcaption [data-testid="person-name"]').text()).toBe('Анна Петрова')
    expect(figure.get('figcaption .person__caption').html()).toContain('<b>редактор</b>')
    const img = figure.get('img')
    expect(img.attributes('alt')).toBe('')
    expect(img.attributes('srcset')).toContain('anna-320.webp')
  })

  it('shows the first letter of the name, hidden from screen readers, when there is no photo', () => {
    const wrapper = mount(PostBlocks, {
      props: {
        document: document([{ id: 'p1', type: 'person', data: { photo: '', name: 'анна', caption: '' } }]),
      },
    })
    const initial = wrapper.get('.person__initial')
    expect(initial.text()).toBe('А')
    expect(initial.attributes('aria-hidden')).toBe('true')
    expect(wrapper.find('img').exists()).toBe(false)
    expect(wrapper.find('.person__caption').exists()).toBe(false)
  })

  it('draws the number as one paragraph: the value in large type over its caption', () => {
    const wrapper = mount(PostBlocks, {
      props: {
        document: document([
          { id: 'n1', type: 'number', data: { value: '42 %', caption: 'рост <i>за год</i>' } },
        ]),
      },
    })
    const paragraph = wrapper.get('[data-testid="post-block-number"]')
    expect(paragraph.element.tagName).toBe('P')
    expect(paragraph.get('strong').text()).toBe('42 %')
    expect(paragraph.get('.number__caption').html()).toContain('<i>за год</i>')
  })

  it('draws a value with markup as text, never as HTML', () => {
    const wrapper = mount(PostBlocks, {
      props: { document: document([{ id: 'n1', type: 'number', data: { value: '<b>1</b>', caption: '' } }]) },
    })
    expect(wrapper.get('strong').text()).toBe('<b>1</b>')
    expect(wrapper.find('strong b').exists()).toBe(false)
  })
})
