// Pasting and dropping files into the editor (E05-11, ADR-0142): which blocks the files become, the refusal of other
// files, text pastes left alone, and where a drop lands.
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { acceptFiles, filesOf, planFiles, refusedMessage, type FileBlock } from '../../editor/files'
import { kindOf } from '../../editor/media-kinds'

const file = (name: string, type: string) => new File(['x'], name, { type })
const jpeg = (name = 'photo.jpg') => file(name, 'image/jpeg')
const mp4 = (name = 'clip.mp4') => file(name, 'video/mp4')
const pdf = () => file('report.pdf', 'application/pdf')

/** A clipboard or drag transfer with `files` and `text`. */
function transfer(files: File[], text = '', types = files.length > 0 ? ['Files'] : ['text/plain']) {
  return {
    files,
    types,
    dropEffect: 'none',
    getData: (type: string) => (type === 'text/plain' ? text : ''),
  } as unknown as DataTransfer
}

function event(
  type: string,
  data: DataTransfer,
  init: { clientY?: number; relatedTarget?: Node | null } = {},
) {
  const created = new Event(type, { bubbles: true, cancelable: true })
  Object.defineProperty(created, type === 'paste' ? 'clipboardData' : 'dataTransfer', { value: data })
  Object.defineProperty(created, 'clientY', { value: init.clientY ?? 0 })
  Object.defineProperty(created, 'relatedTarget', { value: init.relatedTarget ?? null })
  return created
}

describe('files', () => {
  it('тип файла узнаётся по MIME, а без него — по расширению', () => {
    expect(kindOf(jpeg())).toBe('image')
    expect(kindOf(file('a.webp', 'image/webp'))).toBe('image')
    expect(kindOf(file('a.mov', 'video/quicktime'))).toBe('video')
    expect(kindOf(file('IMG_1.JPG', ''))).toBe('image')
    expect(kindOf(file('clip.webm', 'application/octet-stream'))).toBe('video')
    expect(kindOf(pdf())).toBeNull()
    expect(kindOf(file('setup.exe', 'application/x-msdownload'))).toBeNull()
    expect(kindOf(file('a.svg', 'image/svg+xml'))).toBeNull()
    expect(kindOf(file('a.heic', 'image/heic'))).toBeNull()
  })

  it('одна картинка — «Фото», несколько подряд — «Галерея», видео — отдельный блок по порядку', () => {
    const [a, b, c] = [jpeg('a.jpg'), jpeg('b.jpg'), jpeg('c.jpg')]
    const clip = mp4()
    expect(planFiles([a])).toEqual({ blocks: [{ type: 'image', file: a }], refused: [] })
    expect(planFiles([a, b]).blocks).toEqual([{ type: 'gallery', files: [a, b] }])
    expect(planFiles([a, b, clip, c]).blocks).toEqual([
      { type: 'gallery', files: [a, b] },
      { type: 'video', file: clip },
      { type: 'image', file: c },
    ])
    const many = Array.from({ length: 12 }, (_, at) => jpeg(`${at}.jpg`))
    expect(planFiles(many).blocks).toEqual([{ type: 'gallery', files: many }])
  })

  it('неподходящие файлы отказаны и названы, подходящие вставляются', () => {
    const a = jpeg()
    const refused = pdf()
    expect(planFiles([refused, a])).toEqual({ blocks: [{ type: 'image', file: a }], refused: [refused] })
    expect(refusedMessage([refused, file('', 'application/zip')])).toBe(
      'Такой файл нельзя вставить: report.pdf, файл без имени. Подходят фото JPEG, PNG, GIF, WebP и видео MP4, MOV, WebM.',
    )
  })

  it('вставка с текстом остаётся текстовой, перенос берёт файлы всегда', () => {
    expect(filesOf(transfer([jpeg()], 'A1\tB1'), true)).toEqual([])
    expect(filesOf(transfer([jpeg()], 'A1\tB1'), false)).toHaveLength(1)
    expect(filesOf(transfer([], 'текст'), true)).toEqual([])
    expect(filesOf(transfer([jpeg()]), true)).toHaveLength(1)
    expect(filesOf(null, true)).toEqual([])
  })
})

describe('acceptFiles', () => {
  let holder: HTMLElement
  let blocks: HTMLElement[]
  let stop: () => void
  let current: number
  const insert = vi.fn<(blocks: FileBlock[], index: number) => void>()
  const refuse = vi.fn<(message: string) => void>()

  beforeEach(() => {
    holder = document.createElement('div')
    // Three blocks 100 px high, one under another from the top of the page.
    blocks = [0, 1, 2].map((at) => {
      const block = document.createElement('div')
      block.className = 'ce-block'
      block.getBoundingClientRect = () => ({ top: at * 100, height: 100 }) as DOMRect
      holder.append(block)
      return block
    })
    document.body.append(holder)
    current = 0
    insert.mockReset()
    refuse.mockReset()
    stop = acceptFiles(holder, { current: () => current, insert, refuse })
  })

  afterEach(() => {
    stop()
    holder.remove()
  })

  it('вставленная картинка становится блоком после блока с кареткой, и Editor.js её не видит', () => {
    const editorJs = vi.fn()
    holder.addEventListener('paste', editorJs)
    current = 1
    const photo = jpeg()
    const paste = event('paste', transfer([photo]))
    blocks[1]!.dispatchEvent(paste)
    expect(paste.defaultPrevented).toBe(true)
    expect(editorJs).not.toHaveBeenCalled()
    expect(insert).toHaveBeenCalledWith([{ type: 'image', file: photo }], 2)
  })

  it('без каретки вставка идёт в конец', () => {
    current = -1
    holder.dispatchEvent(event('paste', transfer([jpeg(), jpeg()])))
    expect(insert.mock.calls[0]![1]).toBe(3)
    expect(insert.mock.calls[0]![0][0]!.type).toBe('gallery')
  })

  it('текстовая вставка уходит в Editor.js как раньше', () => {
    const editorJs = vi.fn()
    holder.addEventListener('paste', editorJs)
    const paste = event('paste', transfer([], 'просто текст'))
    blocks[0]!.dispatchEvent(paste)
    expect(paste.defaultPrevented).toBe(false)
    expect(editorJs).toHaveBeenCalled()
    expect(insert).not.toHaveBeenCalled()
  })

  it('неподходящий файл — понятная ошибка и ничего не вставлено', () => {
    holder.dispatchEvent(event('paste', transfer([pdf()])))
    expect(refuse).toHaveBeenCalledWith(expect.stringContaining('Такой файл нельзя вставить: report.pdf'))
    expect(insert).not.toHaveBeenCalled()
  })

  it('перенос подсвечивает место между блоками и вставляет туда', () => {
    const over = event('dragover', transfer([jpeg()]), { clientY: 160 })
    blocks[1]!.dispatchEvent(over)
    expect(over.defaultPrevented).toBe(true)
    expect(holder.dataset.fileDrop).toBe('true')
    expect(blocks[2]!.getAttribute('data-drop')).toBe('before')

    blocks[2]!.dispatchEvent(event('dragover', transfer([jpeg()]), { clientY: 290 }))
    expect(blocks[2]!.getAttribute('data-drop')).toBe('after')

    const photo = jpeg()
    blocks[0]!.dispatchEvent(event('drop', transfer([photo]), { clientY: 20 }))
    expect(insert).toHaveBeenCalledWith([{ type: 'image', file: photo }], 0)
    expect(holder.dataset.fileDrop).toBeUndefined()
    expect(holder.querySelector('[data-drop]')).toBeNull()
  })

  it('подсветка уходит, когда файлы увели из редактора', () => {
    blocks[0]!.dispatchEvent(event('dragover', transfer([jpeg()]), { clientY: 10 }))
    blocks[0]!.dispatchEvent(event('dragleave', transfer([jpeg()]), { relatedTarget: blocks[1]! }))
    expect(holder.dataset.fileDrop).toBe('true')
    blocks[0]!.dispatchEvent(event('dragleave', transfer([jpeg()]), { relatedTarget: document.body }))
    expect(holder.dataset.fileDrop).toBeUndefined()
  })

  it('перетаскивание текста не трогается', () => {
    const over = event('dragover', transfer([], 'текст'), { clientY: 10 })
    blocks[0]!.dispatchEvent(over)
    expect(over.defaultPrevented).toBe(false)
    expect(holder.dataset.fileDrop).toBeUndefined()
  })
})
