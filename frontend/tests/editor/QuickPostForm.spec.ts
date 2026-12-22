import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import QuickPostForm from '../../components/editor/QuickPostForm.vue'
import type { PublishInput, PublishOutcome } from '../../api/publish'
import { imageMessages, type ImageUpload } from '../../editor/image'
import type { QuickPostHandoff } from '../../editor/quick-post'
import {
  silenceBeforeAsking,
  type VideoConfig,
  type VideoProgress,
  type VideoUpload,
} from '../../editor/video-processing'

// The quick post above the feed (E05-29, docs/ui/editor.md, ADR-0055): plain text and photos published without the
// full editor, the checks of publishing (E05-09: an empty post is not sent, the server's refusal is shown and the text
// stays), «Развернуть» with everything written, and an invitation to sign in for a guest.
const topics = [{ id: '0195f3a0-0000-7000-8000-0000000000t1', name: 'Книги', nickname: 'books' }]
const published: PublishOutcome = {
  status: 'published',
  post: {} as never,
  path: '/u/anna/0195f3a0-0000-7000-8000-000000000001',
}

let wrapper: VueWrapper
const listeners = new Set<(progress: VideoProgress) => void>()

const progress = (media: string, patch: Partial<VideoProgress> = {}): VideoProgress => ({
  media,
  status: 'processing',
  progress: 0,
  failure: null,
  poster: null,
  width: null,
  height: null,
  ...patch,
})

/** The `media.video` event of the account's topic. */
async function emit(event: VideoProgress) {
  listeners.forEach((listener) => listener(event))
  await flushPromises()
}

function mountForm(
  options: {
    signedIn?: boolean
    publish?: (input: PublishInput) => Promise<PublishOutcome>
    uploadImage?: (file: File) => Promise<ImageUpload>
    measure?: (url: string) => Promise<{ width: number; height: number } | null>
    video?: Partial<VideoConfig>
  } = {},
) {
  wrapper = mount(QuickPostForm, {
    attachTo: document.body,
    props: {
      topics,
      signedIn: options.signedIn ?? true,
      publish: options.publish ?? vi.fn(async () => published),
      uploadImage:
        options.uploadImage ?? vi.fn(async (): Promise<ImageUpload> => ({ status: 'uploaded', media: 'm1' })),
      video: {
        upload: async (file: File): Promise<VideoUpload> => ({
          status: 'uploaded',
          media: `v-${file.name}`,
          video: progress(`v-${file.name}`, { status: 'pending' }),
        }),
        state: async () => null,
        follow: (onProgress) => {
          listeners.add(onProgress)
          return () => listeners.delete(onProgress)
        },
        ...options.video,
      },
      measure: options.measure ?? (async () => ({ width: 40, height: 30 })),
      preview: (file: File) => `blob:${file.name}`,
    },
  })
  return wrapper
}

async function attach(...names: string[]) {
  const input = wrapper.get<HTMLInputElement>('[data-testid="quick-post-file"]')
  const files = names.map(
    (name) => new File(['x'], name, { type: name.endsWith('.mp4') ? 'video/mp4' : 'image/jpeg' }),
  )
  Object.defineProperty(input.element, 'files', { value: files, configurable: true })
  await input.trigger('change')
  // A video loads its code on the first use.
  await vi.dynamicImportSettled()
  await flushPromises()
}

const publishButton = () => wrapper.get<HTMLButtonElement>('[data-testid="quick-post-publish"]')

afterEach(() => wrapper?.unmount())

describe('QuickPostForm', () => {
  it('shows a guest an invitation to sign in instead of the form', async () => {
    mountForm({ signedIn: false })
    expect(wrapper.find('[data-testid="quick-post-text"]').exists()).toBe(false)
    expect(wrapper.get('[data-testid="quick-post-guest"]').text()).toContain('Войдите, чтобы написать пост.')
    await wrapper.get('[data-testid="quick-post-sign-in"]').trigger('click')
    expect(wrapper.emitted('sign-in')).toHaveLength(1)
  })

  it('does not publish an empty post', async () => {
    const publish = vi.fn(async () => published)
    mountForm({ publish })
    expect(publishButton().element.disabled).toBe(true)
    await wrapper.get('[data-testid="quick-post-text"]').setValue('   \n  ')
    expect(publishButton().element.disabled).toBe(true)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(publish).not.toHaveBeenCalled()
  })

  it('publishes the text without a title into the chosen topic and clears the form', async () => {
    const publish = vi.fn(async (_: PublishInput) => published)
    mountForm({ publish })
    await wrapper.get('[data-testid="quick-post-text"]').setValue('Привет, <мир>\n\nВторой абзац')
    await wrapper.get('[data-testid="quick-post-topic"] button').trigger('click')
    const item = wrapper.findAll('[role="menuitem"]').find((element) => element.text() === 'Книги')!
    await item.trigger('click')
    expect(publishButton().element.disabled).toBe(false)
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    const input = publish.mock.calls[0]![0]
    expect(input.title).toBeNull()
    expect(input.draftId).toBeNull()
    expect(input.blogId).toBe(topics[0]!.id)
    expect(input.body.blocks.map((block) => block.data)).toEqual([
      { text: 'Привет, &lt;мир&gt;' },
      { text: 'Второй абзац' },
    ])
    expect(wrapper.emitted('published')).toEqual([[published.path]])
    expect(wrapper.get<HTMLTextAreaElement>('[data-testid="quick-post-text"]').element.value).toBe('')
  })

  it('publishes with Ctrl+Enter from the text', async () => {
    const publish = vi.fn(async () => published)
    mountForm({ publish })
    const text = wrapper.get('[data-testid="quick-post-text"]')
    await text.setValue('Коротко')
    await text.trigger('keydown', { key: 'Enter', ctrlKey: true })
    await flushPromises()
    expect(publish).toHaveBeenCalledTimes(1)
  })

  it('uploads attached photos with an indicator and publishes them after the text', async () => {
    let finish!: (outcome: ImageUpload) => void
    const uploadImage = vi.fn(() => new Promise<ImageUpload>((resolve) => (finish = resolve)))
    const publish = vi.fn(async (_: PublishInput) => published)
    mountForm({ uploadImage, publish })
    await wrapper.get('[data-testid="quick-post-text"]').setValue('С фото')
    await attach('photo.jpg')

    const photo = wrapper.get('[data-testid="quick-post-photo"]')
    expect(photo.attributes('data-state')).toBe('uploading')
    expect(photo.text()).toContain(imageMessages.uploading)
    expect(publishButton().element.disabled).toBe(true)
    expect(wrapper.get<HTMLButtonElement>('[data-testid="quick-post-expand"]').element.disabled).toBe(true)

    finish({ status: 'uploaded', media: 'm1' })
    await flushPromises()
    expect(wrapper.get('[data-testid="quick-post-photo"]').attributes('data-state')).toBe('ready')
    await wrapper.get('form').trigger('submit')
    await flushPromises()

    expect(publish.mock.calls[0]![0].body.blocks).toEqual([
      expect.objectContaining({ type: 'paragraph', data: { text: 'С фото' } }),
      expect.objectContaining({ type: 'image', data: { media: 'm1', width: 40, height: 30, caption: '' } }),
    ])
  })

  it('publishes a photo without text', async () => {
    const publish = vi.fn(async (_: PublishInput) => published)
    mountForm({ publish })
    await attach('photo.jpg')
    expect(publishButton().element.disabled).toBe(false)
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(publish.mock.calls[0]![0].body.blocks.map((block) => block.type)).toEqual(['image'])
  })

  it('shows why a photo failed, retries it, and leaves out a removed one', async () => {
    const uploadImage = vi
      .fn<(file: File) => Promise<ImageUpload>>()
      .mockResolvedValueOnce({ status: 'unsupported' })
      .mockResolvedValueOnce({ status: 'uploaded', media: 'm1' })
    mountForm({ uploadImage })
    await attach('photo.jpg')
    const photo = () => wrapper.get('[data-testid="quick-post-photo"]')
    expect(photo().attributes('data-state')).toBe('error')
    expect(photo().get('[role="alert"]').text()).toContain(imageMessages.unsupported)
    expect(publishButton().element.disabled).toBe(true)

    await photo().get('[data-testid="quick-post-photo-retry"]').trigger('click')
    await flushPromises()
    expect(photo().attributes('data-state')).toBe('ready')

    await photo().get('[data-testid="quick-post-photo-remove"]').trigger('click')
    expect(wrapper.find('[data-testid="quick-post-photo"]').exists()).toBe(false)
    expect(publishButton().element.disabled).toBe(true)
  })

  it('says a picked file that is not a picture cannot be read, without uploading it', async () => {
    const uploadImage = vi.fn(async (): Promise<ImageUpload> => ({ status: 'uploaded', media: 'm1' }))
    mountForm({ uploadImage, measure: async () => null })
    await attach('broken.jpg')
    expect(wrapper.get('[data-testid="quick-post-photo"]').text()).toContain(imageMessages.unreadable)
    expect(wrapper.find('[data-testid="quick-post-photo-retry"]').exists()).toBe(false)
    expect(uploadImage).not.toHaveBeenCalled()
  })

  it('keeps the text and shows the refusal when publishing fails, and tries again with the same draft', async () => {
    const draftId = '0195f3a0-0000-7000-8000-0000000000d1'
    const publish = vi
      .fn<(input: PublishInput) => Promise<PublishOutcome>>()
      .mockResolvedValueOnce({ status: 'error', draftId })
      .mockResolvedValueOnce({ status: 'email-not-confirmed', draftId })
    mountForm({ publish })
    await wrapper.get('[data-testid="quick-post-text"]').setValue('Не уйдёт')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.get('[data-testid="quick-post-error"]').text()).toBe(
      'Не удалось опубликовать пост. Попробуйте ещё раз.',
    )
    expect(wrapper.get<HTMLTextAreaElement>('[data-testid="quick-post-text"]').element.value).toBe('Не уйдёт')

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(publish.mock.calls[1]![0].draftId).toBe(draftId)
    expect(wrapper.get('[data-testid="quick-post-error"]').text()).toContain('подтвердите почту')
  })

  it('asks for the sign-in when the session is gone', async () => {
    mountForm({ publish: async () => ({ status: 'unauthorized' }) })
    await wrapper.get('[data-testid="quick-post-text"]').setValue('Текст')
    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(wrapper.emitted('unauthorized')).toHaveLength(1)
  })

  it('hands the text, the photos and the topic to the full editor with «Развернуть»', async () => {
    mountForm()
    await wrapper.get('[data-testid="quick-post-text"]').setValue('Длинная мысль')
    await wrapper.get('[data-testid="quick-post-topic"] button').trigger('click')
    await wrapper
      .findAll('[role="menuitem"]')
      .find((element) => element.text() === 'Книги')!
      .trigger('click')
    await attach('photo.jpg')
    await wrapper.get('[data-testid="quick-post-expand"]').trigger('click')

    const [handoff] = wrapper.emitted<[QuickPostHandoff]>('expand')![0]!
    expect(handoff.topicId).toBe(topics[0]!.id)
    expect(handoff.document.blocks).toEqual([
      expect.objectContaining({ type: 'paragraph', data: { text: 'Длинная мысль' } }),
      expect.objectContaining({ type: 'image', data: { media: 'm1', width: 40, height: 30, caption: '' } }),
    ])
  })

  const video = () => wrapper.get('[data-testid="quick-post-video"]')

  it('uploads a video, shows its processing in percent and then the poster, and publishes it in the order attached', async () => {
    const publish = vi.fn(async (_: PublishInput) => published)
    let finish!: (outcome: VideoUpload) => void
    const upload = vi.fn(() => new Promise<VideoUpload>((resolve) => (finish = resolve)))
    mountForm({ publish, video: { upload } })
    await wrapper.get('[data-testid="quick-post-text"]').setValue('Ролик')
    await attach('clip.mp4', 'photo.jpg')
    expect(video().attributes('data-state')).toBe('uploading')
    expect(video().text()).toContain('Загружаем видео…')
    expect(publishButton().element.disabled).toBe(true)
    expect(wrapper.get<HTMLButtonElement>('[data-testid="quick-post-expand"]').element.disabled).toBe(true)

    finish({ status: 'uploaded', media: 'v1', video: null })
    await flushPromises()
    expect(video().attributes('data-state')).toBe('processing')
    expect(video().text()).toContain('Обработка видео: 0 %')
    await emit(progress('v1', { progress: 42 }))
    await emit(progress('other', { progress: 90 }))
    expect(video().text()).toContain('Обработка видео: 42 %')
    expect(video().get('progress').attributes('value')).toBe('42')

    await emit(progress('v1', { status: 'ready', progress: 100, poster: 'https://api/v1.jpg' }))
    expect(video().attributes('data-state')).toBe('ready')
    expect(video().get('img').attributes('src')).toBe('https://api/v1.jpg')

    await wrapper.get('form').trigger('submit')
    await flushPromises()
    expect(publish.mock.calls[0]![0].body.blocks.map(({ type, data }) => ({ type, data }))).toEqual([
      { type: 'paragraph', data: { text: 'Ролик' } },
      { type: 'video', data: { media: 'v1', caption: '' } },
      { type: 'image', data: { media: 'm1', width: 40, height: 30, caption: '' } },
    ])
    expect(listeners.size).toBe(0)
  })

  it('publishes and hands over a video that is still being processed', async () => {
    mountForm()
    await attach('soon.mp4')
    expect(video().attributes('data-state')).toBe('processing')
    expect(publishButton().element.disabled).toBe(false)
    await wrapper.get('[data-testid="quick-post-expand"]').trigger('click')
    const [handoff] = wrapper.emitted<[QuickPostHandoff]>('expand')![0]!
    expect(handoff.document.blocks).toEqual([
      expect.objectContaining({ type: 'video', data: { media: 'v-soon.mp4', caption: '' } }),
    ])
  })

  it('shows why a video failed, retries it only when that may help, and leaves it out of the post', async () => {
    const upload = vi
      .fn<(file: File) => Promise<VideoUpload>>()
      .mockResolvedValueOnce({ status: 'error' })
      .mockResolvedValueOnce({ status: 'uploaded', media: 'f1', video: null })
      .mockResolvedValueOnce({ status: 'uploaded', media: 'f2', video: null })
    mountForm({ video: { upload } })
    await attach('clip.mp4')
    expect(video().get('[role="alert"]').text()).toContain('Не удалось загрузить видео.')
    await video().get('[data-testid="quick-post-video-retry"]').trigger('click')
    await flushPromises()
    expect(video().attributes('data-state')).toBe('processing')

    await emit(progress('f1', { status: 'failed', failure: 'video_processing_failed' }))
    expect(video().get('[role="alert"]').text()).toContain('Не удалось обработать видео.')
    expect(publishButton().element.disabled).toBe(true)
    await video().get('[data-testid="quick-post-video-retry"]').trigger('click')
    await flushPromises()

    await emit(progress('f2', { status: 'failed', failure: 'video_too_long' }))
    expect(video().get('[role="alert"]').text()).toBe('Видео слишком длинное: можно не больше 10 минут.')
    expect(video().find('[data-testid="quick-post-video-retry"]').exists()).toBe(false)
    expect(publishButton().element.disabled).toBe(true)

    await video().get('[data-testid="quick-post-video-remove"]').trigger('click')
    expect(wrapper.find('[data-testid="quick-post-video"]').exists()).toBe(false)
    expect(listeners.size).toBe(0)
  })

  it('asks the server for the state of a video when its last event is lost, and stops with the form', async () => {
    const state = vi.fn(async (media: string) => progress(media, { progress: 10 }))
    mountForm({ video: { state } })
    await attach('lost.mp4')
    expect(state).toHaveBeenCalledTimes(1)
    vi.useFakeTimers()
    try {
      await emit(progress('v-lost.mp4', { progress: 60 }))
      state.mockImplementation(async (media) =>
        progress(media, { status: 'ready', progress: 100, poster: 'p' }),
      )
      await vi.advanceTimersByTimeAsync(silenceBeforeAsking.first)
      expect(state).toHaveBeenCalledTimes(2)
      expect(video().attributes('data-state')).toBe('ready')
    } finally {
      vi.useRealTimers()
    }
    await attach('gone.mp4')
    wrapper.unmount()
    expect(listeners.size).toBe(0)
  })

  it('takes ten photos and videos together', async () => {
    mountForm()
    await attach('a.mp4', ...Array.from({ length: 10 }, (_, index) => `${index}.jpg`))
    expect(wrapper.findAll('[data-testid="quick-post-video"]')).toHaveLength(1)
    expect(wrapper.findAll('[data-testid="quick-post-photo"]')).toHaveLength(9)
    expect(wrapper.get<HTMLButtonElement>('[data-testid="quick-post-attach"]').element.disabled).toBe(true)
  })
})
