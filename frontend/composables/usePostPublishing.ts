// Writing a post through the site's server (ADR-0018), the same for the full editor (/write, E05-09) and the quick post
// above the feed (E05-29, ADR-0055): the topics to choose from, publishing (server/routes/bff/publish.post.ts) and
// uploading a photo to the media service (server/routes/bff/media.post.ts). A guest gets `unauthorized` without a
// request; the page opens the sign-in window for it (ADR-0032). The full editor autosaves its draft through
// server/routes/bff/draft.put.ts (E05-22, ADR-0131); a guest's draft stays in the browser. «Сохранить» of a published
// post's edit goes through server/routes/bff/post-edit.put.ts (E07-16, ADR-0157).
import type { DraftSaveInput, DraftSaveOutcome } from '~/api/drafts'
import type { PostEditInput, PostEditOutcome } from '~/api/post-edit'
import type { PublishInput, PublishOutcome } from '~/api/publish'
import type { Topic } from '~/api/topics'
import { isVideoState, videoEventType, videoProgressOf, type MediaUpload, type VideoState } from '~/api/media'
import type { ImageUpload } from '~/editor/image'
import type { VideoConfig } from '~/editor/video-processing'
import type { AttachmentToolConfig } from '~/editor/attachment'
import type { QuickPostHandoff } from '~/editor/quick-post'
import { trackFunnelStep } from './useFunnels'

export function usePostPublishing() {
  const account = useAccount()

  // The publishing funnel (E17-09, ADR-0268): a draft kept on the server and a published post, with consent only.
  const publish = async (input: PublishInput): Promise<PublishOutcome> => {
    const outcome: PublishOutcome = !account.value.signedIn
      ? { status: 'unauthorized' }
      : await $fetch<PublishOutcome>('/bff/publish', { method: 'POST', body: input }).catch(
          (error: { statusCode?: number }): PublishOutcome =>
            error.statusCode === 401
              ? { status: 'unauthorized' }
              : { status: 'error', draftId: input.draftId },
        )
    if (outcome.status === 'published') trackFunnelStep('publishing', 'published')
    return outcome
  }

  const saveDraft = async (input: DraftSaveInput): Promise<DraftSaveOutcome> => {
    const outcome: DraftSaveOutcome = !account.value.signedIn
      ? { status: 'unauthorized' }
      : await $fetch<DraftSaveOutcome>('/bff/draft', { method: 'PUT', body: input }).catch(
          (error: { statusCode?: number }): DraftSaveOutcome =>
            error.statusCode === 401 ? { status: 'unauthorized' } : { status: 'error' },
        )
    if (outcome.status === 'saved') trackFunnelStep('publishing', 'draft-saved')
    return outcome
  }

  const saveEdit = async (input: PostEditInput): Promise<PostEditOutcome> =>
    !account.value.signedIn
      ? { status: 'unauthorized' }
      : $fetch<PostEditOutcome>('/bff/post-edit', { method: 'PUT', body: input }).catch(
          (error: { statusCode?: number }): PostEditOutcome =>
            error.statusCode === 401 ? { status: 'unauthorized' } : { status: 'error' },
        )

  const uploadImage = async (file: File): Promise<ImageUpload> => {
    if (!account.value.signedIn) return { status: 'unauthorized' }
    const form = new FormData()
    form.append('file', file, file.name)
    const outcome = await $fetch<MediaUpload>('/bff/media', { method: 'POST', body: form }).catch(
      (): MediaUpload => ({ status: 'error' }),
    )
    return outcome.status === 'uploaded' ? { status: 'uploaded', media: outcome.media.id } : outcome
  }

  // The «Видео» block (E06-14, ADR-0136): the upload through server/routes/bff/video.post.ts, the processing from the
  // account's `media.video` events and from bff/video-state: after the upload and a reconnect, when a block is drawn again,
  // and when no event comes for long.
  const apiBase = useRuntimeConfig().public.apiBase as string
  const channel = useRealtime()
  const video: VideoConfig = {
    async upload(file) {
      if (!account.value.signedIn) return { status: 'unauthorized' }
      const form = new FormData()
      form.append('file', file, file.name)
      const outcome = await $fetch<MediaUpload>('/bff/video', { method: 'POST', body: form }).catch(
        (): MediaUpload => ({ status: 'error' }),
      )
      if (outcome.status !== 'uploaded') return outcome
      const state = outcome.media.video
      return {
        status: 'uploaded',
        media: outcome.media.id,
        video: state ? videoProgressOf(state, apiBase) : null,
      }
    },
    async state(media) {
      const answer = await $fetch<{ video: VideoState | null }>('/bff/video-state', {
        query: { media },
      }).catch(() => null)
      return answer?.video ? videoProgressOf(answer.video, apiBase) : null
    },
    follow(onProgress, onReconnect) {
      if (!channel) return () => undefined
      const offEvent = channel.on((event) => {
        if (event.type === videoEventType && event.topic.startsWith('account:') && isVideoState(event.data))
          onProgress(videoProgressOf(event.data, apiBase))
      })
      const offReconnect = channel.onReconnect(onReconnect)
      return () => {
        offEvent()
        offReconnect()
      }
    },
  }

  /** A published post opens on its page; the feeds ask again when they open next, so the new post is there. */
  function openPublished(path: string, replace = false) {
    clearNuxtData((key) => key.startsWith('feed'))
    void navigateTo(path, { replace })
  }

  // The «Аудио» and «Файл» blocks (E05-18, ADR-0158): the upload through server/routes/bff/attachment.post.ts; the
  // block checks the kind the media service recognised by content.
  const attachment: AttachmentToolConfig = {
    apiBase,
    async upload(file) {
      if (!account.value.signedIn) return { status: 'unauthorized' }
      const form = new FormData()
      form.append('file', file, file.name)
      const outcome = await $fetch<MediaUpload>('/bff/attachment', { method: 'POST', body: form }).catch(
        (): MediaUpload => ({ status: 'error' }),
      )
      if (outcome.status !== 'uploaded') return outcome
      const { id, kind, fileName, size } = outcome.media
      return { status: 'uploaded', media: id, kind, name: fileName ?? '', size }
    },
  }

  return { account, publish, saveDraft, saveEdit, uploadImage, video, attachment, openPublished }
}

/** The topics a post can go to; an unavailable list leaves «Без темы» only. Read once per page and shared. */
export function useTopics() {
  return useAsyncData('topics', () => $fetch<Topic[]>('/bff/topics').catch(() => [] as Topic[]), {
    lazy: true,
    default: () => [] as Topic[],
  })
}

/**
 * The quick post's state shared across the page (ADR-0055): whether the phone sheet of the quick post is open, and the
 * text and photos «Развернуть» hands to the full editor (taken once by /write).
 */
export function useQuickPost() {
  const sheetOpen = useState('quick-post:sheet', () => false)
  const handoff = useState<QuickPostHandoff | null>('quick-post:handoff', () => null)
  return { sheetOpen, handoff }
}
