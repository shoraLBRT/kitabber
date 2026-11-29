import type { API, BlockAPI, BlockToolConstructorOptions } from '@editorjs/editorjs'
import { afterEach, describe, expect, it, vi } from 'vitest'
import {
  AudioTool,
  FileTool,
  type AttachmentToolConfig,
  type AttachmentUpload,
  type AudioData,
  type FileData,
} from '../../editor/attachment'
import { isEmptyDocument, toPostDocument } from '../../editor/document'
import { audioPath, fileLabelOf, filePath, fileSizeText, fileTypeOf } from '../../utils/attachments'

// E05-18: the «Аудио» and «Файл» blocks — the upload with its states, the player that fetches nothing until played,
// the file's name, size and type, the reasons of a failure, and the document that keeps only uploaded files.

type Tool = typeof AudioTool | typeof FileTool

function tool<T extends Tool>(
  Kind: T,
  upload: AttachmentToolConfig['upload'],
  data: Partial<AudioData & FileData> = {},
) {
  const dispatchChange = vi.fn()
  const remove = vi.fn()
  const api = {
    blocks: { getBlockIndex: () => 2, getCurrentBlockIndex: () => 2, insert: vi.fn(), delete: remove },
    caret: { setToBlock: vi.fn() },
  } as unknown as API
  const instance = new Kind({
    data,
    api,
    block: { id: 'b1', dispatchChange } as unknown as BlockAPI,
    readOnly: false,
    config: { upload, apiBase: 'https://api.example' },
  } as BlockToolConstructorOptions<never, AttachmentToolConfig>) as InstanceType<T>
  const element = instance.render()
  document.body.append(element)
  return { instance, element, dispatchChange, remove }
}

const uploaded = (kind: string, name: string, size: number) => async (): Promise<AttachmentUpload> => ({
  status: 'uploaded',
  media: 'm1',
  kind,
  name,
  size,
})

afterEach(() => {
  document.body.replaceChildren()
})

describe('the audio block', () => {
  it('plays the uploaded file in the browser player that loads nothing until played', async () => {
    const { instance, element, dispatchChange } = tool(AudioTool, uploaded('audio', 'voice.mp3', 3000))
    expect(element.dataset.state).toBe('empty')

    const pending = instance.uploadFile(new File(['x'], 'voice.mp3', { type: 'audio/mpeg' }))
    expect(element.dataset.state).toBe('uploading')
    expect(element.querySelector('[role="progressbar"]')).not.toBeNull()
    await pending

    expect(element.dataset.state).toBe('ready')
    const player = element.querySelector<HTMLAudioElement>('[data-testid="audio-player"]')!
    expect(player.controls).toBe(true)
    expect(player.preload).toBe('none')
    expect(player.getAttribute('src')).toBe('https://api.example/api/v1/media/m1/audio')
    expect(dispatchChange).toHaveBeenCalled()
    expect(instance.save()).toEqual({ media: 'm1', caption: '' })
  })

  it('refuses a file that is not audio, even one the media service took', async () => {
    const { instance, element } = tool(AudioTool, uploaded('image', 'photo.jpg', 100))

    await instance.uploadFile(new File(['x'], 'photo.jpg'))

    expect(element.dataset.state).toBe('error')
    expect(element.querySelector('[role="alert"]')!.textContent).toContain('MP3')
    expect(element.querySelector('[data-testid="audio-retry"]')).toBeNull()
    expect(element.querySelector('[data-testid="audio-replace"]')).not.toBeNull()
    expect(instance.save().media).toBe('')
  })

  it('offers to retry a failed upload and removes the block on «Удалить»', async () => {
    let calls = 0
    const { instance, element, remove } = tool(AudioTool, async () =>
      ++calls === 1
        ? { status: 'error' }
        : { status: 'uploaded', media: 'm2', kind: 'audio', name: 'a.ogg', size: 9 },
    )

    await instance.uploadFile(new File(['x'], 'a.ogg'))
    expect(element.dataset.state).toBe('error')
    element.querySelector<HTMLButtonElement>('[data-testid="audio-retry"]')!.click()
    await vi.waitFor(() => expect(element.dataset.state).toBe('ready'))
    expect(instance.save().media).toBe('m2')
    // A ready block has no «Удалить» of its own: the block's menu removes it.
    expect(element.querySelector('[data-testid="audio-remove"]')).toBeNull()
    expect(remove).not.toHaveBeenCalled()
  })

  it('shows a saved file again at once', () => {
    const { element } = tool(AudioTool, uploaded('audio', 'a.mp3', 1), { media: 'saved', caption: 'Голос' })

    expect(element.dataset.state).toBe('ready')
    expect(element.querySelector('audio')!.getAttribute('src')).toBe(
      'https://api.example/api/v1/media/saved/audio',
    )
    expect(element.querySelector('figcaption')!.innerHTML).toBe('Голос')
  })
})

describe('the file block', () => {
  it('shows the uploaded file with its name, size and type', async () => {
    const { instance, element } = tool(FileTool, uploaded('file', 'Статья.pdf', 1_572_864))

    await instance.uploadFile(new File(['x'], 'Статья.pdf'))

    expect(element.dataset.state).toBe('ready')
    expect(element.querySelector('[data-testid="file-name"]')!.textContent).toBe('Статья.pdf')
    expect(element.querySelector('[data-testid="file-size"]')!.textContent).toBe('1,5 МБ')
    expect(element.querySelector<HTMLElement>('.ce-file__type')!.dataset.type).toBe('pdf')
    expect(instance.save()).toEqual({ media: 'm1', name: 'Статья.pdf', size: 1_572_864 })
  })

  it.each([
    ['unsupported', 'PDF'],
    ['too-large', '50 МБ'],
  ] as const)(
    'says why a file is refused (%s) without offering the same file again',
    async (status, text) => {
      const { instance, element } = tool(FileTool, async () => ({ status }))

      await instance.uploadFile(new File(['x'], 'setup.exe'))

      expect(element.dataset.state).toBe('error')
      expect(element.querySelector('[role="alert"]')!.textContent).toContain(text)
      expect(element.querySelector('[data-testid="file-retry"]')).toBeNull()
    },
  )

  it('removes the block on «Удалить» after a failure', async () => {
    const { instance, element, remove } = tool(FileTool, async () => ({ status: 'error' }))

    await instance.uploadFile(new File(['x'], 'a.pdf'))
    element.querySelector<HTMLButtonElement>('[data-testid="file-remove"]')!.click()

    expect(remove).toHaveBeenCalledWith(2)
  })
})

describe('the document', () => {
  it('keeps only blocks with an uploaded file', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'a', type: 'audio', data: { media: 'm1', caption: 'Голос' } },
        { id: 'b', type: 'audio', data: { media: '', caption: '' } },
        { id: 'c', type: 'file', data: { media: 'm2', name: 'a.pdf', size: 10 } },
        { id: 'd', type: 'file', data: { media: '', name: '', size: 0 } },
      ],
    })

    expect(document.blocks).toEqual([
      { id: 'a', type: 'audio', data: { media: 'm1', caption: 'Голос' } },
      { id: 'c', type: 'file', data: { media: 'm2', name: 'a.pdf', size: 10 } },
    ])
    expect(isEmptyDocument(document)).toBe(false)
  })
})

describe('the files of a post', () => {
  it('reads the size as a person does', () => {
    expect(fileSizeText(512)).toBe('512 Б')
    expect(fileSizeText(12_800)).toBe('12,5 КБ')
    expect(fileSizeText(50 * 1024 * 1024)).toBe('50 МБ')
  })

  it('gives a type and a label by the extension', () => {
    expect([fileTypeOf('a.PDF'), fileTypeOf('b.docx'), fileTypeOf('c.7z'), fileTypeOf('d')]).toEqual([
      'pdf',
      'document',
      'archive',
      'other',
    ])
    expect([fileLabelOf('Отчёт.xlsx'), fileLabelOf('README')]).toEqual(['XLSX', 'ФАЙЛ'])
  })

  it('opens the audio and the download from the API', () => {
    expect(audioPath('a b')).toBe('/api/v1/media/a%20b/audio')
    expect(filePath('m1')).toBe('/api/v1/media/m1/file')
  })
})
