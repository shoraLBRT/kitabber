import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import type { Comment, CommentAttachment, CommentsState } from '../../api/comments'
import {
  attachable,
  attachmentInputs,
  localAttachments,
  type AttachmentUpload,
  type CommentAttachmentDraft,
} from '../../utils/comment-attachments'
import { comment } from './factory'

// The attachments of a comment (E09-10, ADR-0139): the form uploads a picked picture or video at once, shows it with
// «Убрать», keeps to four pictures or one video and sends the uploaded ids; a comment draws its pictures as buttons
// that open the viewer and its video as the player; a deleted comment shows none. The page against the fake API is in
// e2e/comment-attachments.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const found = (comments: Comment[] = []): CommentsState => ({ status: 'found', comments, maxDepth: 3 })

const image = (media: string): CommentAttachment => ({
  media,
  kind: 'image',
  width: 640,
  height: 480,
  sources: [{ url: `https://img.example/${media}-320.webp`, width: 320 }],
  preview: null,
})

function mountTree(state: CommentsState, upload?: (file: File) => Promise<AttachmentUpload>) {
  return mount(CommentTree, {
    props: {
      postId: 'p1',
      signedIn: true,
      state,
      authors: new Map(),
      branches: {},
      ...(upload ? { upload } : {}),
    },
    global: { stubs },
    attachTo: document.body,
  })
}

async function pick(view: ReturnType<typeof mountTree>, kind: 'photo' | 'video', names: string[]) {
  const input = view.get(`[data-testid="comment-form-${kind}-input"]`)
  const files = names.map(
    (name) => new File(['x'], name, { type: kind === 'photo' ? 'image/gif' : 'video/mp4' }),
  )
  Object.defineProperty(input.element, 'files', { value: files, configurable: true })
  await input.trigger('change')
  await flushPromises()
}

beforeEach(() => {
  const teleports = document.createElement('div')
  teleports.id = 'teleports'
  document.body.append(teleports)
})

afterEach(() => {
  localStorage.clear()
  document.body.innerHTML = ''
})

describe('comment attachments', () => {
  it('uploads a picked picture and sends a comment of it alone', async () => {
    const upload = vi.fn(async (): Promise<AttachmentUpload> => ({ status: 'uploaded', media: 'm1' }))
    const view = mountTree(found(), upload)
    const send = view.get('[data-testid="comment-form-send"]')
    expect(send.attributes('disabled')).toBeDefined()

    await pick(view, 'photo', ['funny.gif'])

    expect(upload).toHaveBeenCalledWith(expect.any(File), 'image')
    expect(view.get('[data-testid="comment-form-attachment"]').attributes('data-state')).toBe('ready')
    expect(send.attributes('disabled')).toBeUndefined()
    await view.get('form').trigger('submit')
    const [text, parentId, drafts] = view.emitted('send')![0] as [string, null, CommentAttachmentDraft[]]
    expect([text, parentId]).toEqual(['', null])
    expect(attachmentInputs(drafts)).toEqual([{ media: 'm1', width: 1, height: 1 }])
  })

  it('takes up to four pictures, or one video and nothing else', async () => {
    let next = 0
    const view = mountTree(found(), async () => ({ status: 'uploaded', media: `m${++next}` }))

    await pick(view, 'photo', ['1.png', '2.png', '3.png', '4.png', '5.png'])

    expect(view.findAll('[data-testid="comment-form-attachment"]')).toHaveLength(4)
    expect(view.get('[data-testid="comment-form-photo"]').attributes('disabled')).toBeDefined()
    expect(view.get('[data-testid="comment-form-video"]').attributes('disabled')).toBeDefined()

    for (const remove of view.findAll('[data-testid="comment-form-attachment-remove"]'))
      await remove.trigger('click')
    await pick(view, 'video', ['clip.mp4'])
    expect(view.get('[data-testid="comment-form-photo"]').attributes('disabled')).toBeDefined()
  })

  it('shows why an upload failed and does not send it', async () => {
    const view = mountTree(found(), async () => ({ status: 'too-large' }))

    await pick(view, 'video', ['big.mp4'])

    expect(view.get('[data-testid="comment-form-attachment-error"]').text()).toBe('Файл больше 500 МБ.')
    expect(view.get('[data-testid="comment-form-send"]').attributes('disabled')).toBeDefined()
  })

  it('draws the pictures as buttons that open the viewer, and the video as the player', async () => {
    const withImages = { ...comment('1', null, 1), attachments: [image('a'), image('b')] }
    const withVideo = {
      ...comment('2', null, 1),
      attachments: [
        { media: 'v1', kind: 'video', width: null, height: null, sources: [], preview: null },
      ] satisfies CommentAttachment[],
    }
    const view = mountTree(found([withImages, withVideo]))

    const opens = view.findAll('[data-comment-id="1"] [data-testid="comment-attachment-open"]')
    expect(opens.map((open) => open.attributes('aria-label'))).toEqual([
      'Открыть на весь экран: Фото 1 из 2',
      'Открыть на весь экран: Фото 2 из 2',
    ])
    await opens[1]!.trigger('click')
    expect(document.querySelector('[role="dialog"]')).not.toBeNull()
    expect(view.find('[data-comment-id="2"] [data-testid="comment-attachment-video"]').exists()).toBe(true)
  })

  it('shows no attachments of a deleted comment', () => {
    const stub = { ...comment('1', null, 1), deleted: true, replies: 1, attachments: [image('a')] }
    const view = mountTree(found([stub, comment('2', '1', 2)]))
    expect(view.find('[data-testid="comment-attachments"]').exists()).toBe(false)
  })

  it('knows what the form may still take and what a sent comment shows at once', () => {
    const ready = (kind: 'image' | 'video', media: string): CommentAttachmentDraft => ({
      key: media,
      kind,
      preview: kind === 'image' ? `blob:${media}` : '',
      status: 'ready',
      media,
      width: 10,
      height: 20,
    })
    expect(attachable([])).toEqual({ image: true, video: true })
    expect(attachable([ready('image', 'a')])).toEqual({ image: true, video: false })
    expect(attachable([ready('video', 'v')])).toEqual({ image: false, video: false })
    expect(attachmentInputs([ready('video', 'v'), { ...ready('image', 'b'), status: 'uploading' }])).toEqual([
      { media: 'v' },
    ])
    expect(localAttachments([ready('image', 'a')])[0]!.sources).toEqual([{ url: 'blob:a', width: 10 }])
  })
})
