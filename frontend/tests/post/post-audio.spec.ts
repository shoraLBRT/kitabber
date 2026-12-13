import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import PostAudio from '../../components/post/PostAudio.vue'
import { createApiClient } from '../../api/client'
import {
  audioShown,
  loadPostAudio,
  switchPostAudio,
  type PostAudio as Audio,
  type PostAudioApi,
} from '../../api/post-audio'
import { apiBaseKey } from '../../utils/post-blocks'

// The reading of a long post aloud (E17-12, ADR-0272): the block's states — loading, error with «Повторить», nothing for
// a reader without a reading, the browser's player with the mark of a synthesised voice — and the author's switch, which
// hides it at once. Both profiles against the fake API: e2e/post-audio.spec.ts; the rules: PostAudioApiTests.
const postId = '0195f3a0-0000-7000-8000-0000000000ea'
const audioUrl = '/api/v1/media/0195f3a0-0000-7000-8000-0000000000eb/audio'
const global = { provide: { [apiBaseKey as symbol]: 'http://api.test' } }

function audio(extra: Partial<Audio> = {}): Audio {
  return {
    state: 'ready',
    url: audioUrl,
    automatic: true,
    enabled: true,
    manageable: false,
    generatedAt: '2026-11-20T10:06:00Z',
    ...extra,
  }
}

function api(
  load: () => Promise<Audio | null>,
  save?: (enabled: boolean) => Promise<Audio | null>,
): PostAudioApi {
  return {
    load: vi.fn(load),
    switch: vi.fn((_id: string, enabled: boolean) => (save ?? (() => Promise.resolve(null)))(enabled)),
  }
}

describe('PostAudio', () => {
  it('shows only a hidden status while it is read', () => {
    const wrapper = mount(PostAudio, { props: { postId, shownState: { status: 'loading' } }, global })

    expect(wrapper.find('[data-testid="post-audio-loading"]').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('[role="status"]').text()).toBe('Загружаем озвучку')
    expect(wrapper.find('[data-testid="post-audio"]').exists()).toBe(false)
  })

  it('shows a failure with «Повторить», which reads again', async () => {
    let calls = 0
    const calls$ = api(() => Promise.resolve(calls++ === 0 ? null : audio()))
    const wrapper = mount(PostAudio, { props: { postId, api: calls$ }, global })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-audio-error"]').text()).toContain('Не удалось загрузить озвучку')
    await wrapper.find('[data-testid="post-audio-error"] button').trigger('click')
    await flushPromises()

    expect(calls$.load).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-testid="post-audio-player"]').exists()).toBe(true)
  })

  it('shows nothing to a reader when there is no reading', async () => {
    const wrapper = mount(PostAudio, {
      props: { postId, api: api(() => Promise.resolve(audio({ state: 'none', url: null }))) },
      global,
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-audio"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="post-audio-error"]').exists()).toBe(false)
  })

  it('gives a reader the browser player, never playing by itself, with the mark and no switch', async () => {
    const wrapper = mount(PostAudio, {
      props: { postId, title: 'Как мы строили теплицу', api: api(() => Promise.resolve(audio())) },
      global,
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-audio"] h2').text()).toBe('Послушать пост')
    const player = wrapper.find('[data-testid="post-audio-player"]')
    expect(player.element.tagName).toBe('AUDIO')
    expect(player.attributes('src')).toBe(`http://api.test${audioUrl}`)
    expect(player.attributes('controls')).toBeDefined()
    expect(player.attributes('preload')).toBe('none')
    expect(player.attributes('autoplay')).toBeUndefined()
    expect(player.attributes('aria-label')).toBe('Озвучка поста «Как мы строили теплицу»')
    expect(wrapper.find('[data-testid="post-audio-mark"]').text()).toBe('Озвучено автоматически')
    expect(wrapper.find('[data-testid="post-audio-switch"]').exists()).toBe(false)
  })

  it('names the player without a title too', () => {
    const wrapper = mount(PostAudio, {
      props: { postId, title: null, shownState: { status: 'found', audio: audio() } },
      global,
    })

    expect(wrapper.find('[data-testid="post-audio-player"]').attributes('aria-label')).toBe('Озвучка поста')
  })

  it('lets the author turn the reading off at once and on again', async () => {
    const calls$ = api(
      () => Promise.resolve(audio({ manageable: true })),
      (enabled) =>
        Promise.resolve(
          enabled
            ? audio({ manageable: true })
            : audio({ manageable: true, state: 'off', url: null, enabled: false }),
        ),
    )
    const wrapper = mount(PostAudio, { props: { postId, api: calls$ }, global })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-audio-switch"]').text()).toBe('Отключить озвучку')
    await wrapper.find('[data-testid="post-audio-switch"]').trigger('click')
    await flushPromises()

    expect(calls$.switch).toHaveBeenCalledWith(postId, false)
    expect(wrapper.find('[data-testid="post-audio-player"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="post-audio-off"]').text()).toContain('читатели её не видят')
    expect(wrapper.find('[data-testid="post-audio-switch"]').text()).toBe('Включить озвучку')

    await wrapper.find('[data-testid="post-audio-switch"]').trigger('click')
    await flushPromises()
    expect(calls$.switch).toHaveBeenLastCalledWith(postId, true)
    expect(wrapper.find('[data-testid="post-audio-player"]').exists()).toBe(true)
  })

  it('tells the author when the switch was not saved', async () => {
    const wrapper = mount(PostAudio, {
      props: { postId, api: api(() => Promise.resolve(audio({ manageable: true }))) },
      global,
    })
    await flushPromises()

    await wrapper.find('[data-testid="post-audio-switch"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-testid="post-audio-switch-failed"]').attributes('role')).toBe('alert')
    expect(wrapper.find('[data-testid="post-audio-player"]').exists()).toBe(true)
  })

  it('shows the author that it is being made or failed', () => {
    const pending = mount(PostAudio, {
      props: {
        postId,
        shownState: { status: 'found', audio: audio({ manageable: true, state: 'pending', url: null }) },
      },
      global,
    })
    const failed = mount(PostAudio, {
      props: {
        postId,
        shownState: { status: 'found', audio: audio({ manageable: true, state: 'failed', url: null }) },
      },
      global,
    })

    expect(pending.find('[data-testid="post-audio-pending"]').exists()).toBe(true)
    expect(failed.find('[data-testid="post-audio-failed"]').text()).toContain('после правки поста')
  })
})

describe('audioShown', () => {
  it('shows a reader only a ready player and the author every state but none', () => {
    expect(audioShown(audio())).toBe(true)
    expect(audioShown(audio({ url: null }))).toBe(false)
    expect(audioShown(audio({ state: 'none', url: null }))).toBe(false)
    expect(audioShown(audio({ state: 'pending', url: null }))).toBe(false)
    expect(audioShown(audio({ state: 'off', url: null, manageable: true }))).toBe(true)
    expect(audioShown(audio({ state: 'none', url: null, manageable: true }))).toBe(false)
  })
})

describe('the reading calls', () => {
  it('read and switch through the API, and a failure is null', async () => {
    const fetch = vi.fn(async (request: Request) => {
      if (request.method === 'PUT') {
        expect(await request.json()).toEqual({ enabled: false })
        return Response.json(audio({ state: 'off', enabled: false, manageable: true, url: null }))
      }
      return request.url.includes('broken') ? new Response(null, { status: 502 }) : Response.json(audio())
    })
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })

    expect((await loadPostAudio(client, postId))?.state).toBe('ready')
    expect((await switchPostAudio(client, postId, false))?.state).toBe('off')
    expect(await loadPostAudio(client, 'broken')).toBeNull()
    expect(fetch.mock.calls[0]![0].url).toBe(`http://api.test/api/v1/posts/${postId}/audio`)
  })
})
