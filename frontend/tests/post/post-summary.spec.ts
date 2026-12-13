import { flushPromises, mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import PostSummary from '../../components/post/PostSummary.vue'
import { createApiClient } from '../../api/client'
import {
  loadPostSummary,
  summaryShown,
  switchPostSummary,
  type PostSummary as Summary,
  type PostSummaryApi,
} from '../../api/post-summary'

// The automatic summary of a long post (E17-11, ADR-0271): the block's states — loading, error with «Повторить», nothing
// for a reader without a summary, the summary with the mark of an automatic one — and the author's switch, which hides
// it at once. Both profiles against the fake API: e2e/post-summary.spec.ts; the rules: PostSummaryApiTests.
const postId = '0195f3a0-0000-7000-8000-0000000000ea'

function summary(extra: Partial<Summary> = {}): Summary {
  return {
    state: 'ready',
    text: 'Автор рассказывает, как собрал теплицу.',
    automatic: true,
    enabled: true,
    manageable: false,
    generatedAt: '2026-11-20T10:05:00Z',
    ...extra,
  }
}

function api(
  load: () => Promise<Summary | null>,
  save?: (enabled: boolean) => Promise<Summary | null>,
): PostSummaryApi {
  return {
    load: vi.fn(load),
    switch: vi.fn((_id: string, enabled: boolean) => (save ?? (() => Promise.resolve(null)))(enabled)),
  }
}

describe('PostSummary', () => {
  it('shows only a hidden status while it is read', () => {
    const wrapper = mount(PostSummary, { props: { postId, shownState: { status: 'loading' } } })

    expect(wrapper.find('[data-testid="post-summary-loading"]').attributes('aria-busy')).toBe('true')
    expect(wrapper.find('[role="status"]').text()).toBe('Загружаем краткое содержание')
    expect(wrapper.find('[data-testid="post-summary"]').exists()).toBe(false)
  })

  it('shows a failure with «Повторить», which reads again', async () => {
    let calls = 0
    const calls$ = api(() => Promise.resolve(calls++ === 0 ? null : summary()))
    const wrapper = mount(PostSummary, { props: { postId, api: calls$ } })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-summary-error"]').text()).toContain(
      'Не удалось загрузить краткое содержание',
    )
    await wrapper.find('[data-testid="post-summary-error"] button').trigger('click')
    await flushPromises()

    expect(calls$.load).toHaveBeenCalledTimes(2)
    expect(wrapper.find('[data-testid="post-summary-text"]').exists()).toBe(true)
  })

  it('shows nothing to a reader when there is no summary', async () => {
    const wrapper = mount(PostSummary, {
      props: { postId, api: api(() => Promise.resolve(summary({ state: 'none', text: null }))) },
    })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-summary"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="post-summary-error"]').exists()).toBe(false)
  })

  it('shows the summary with the mark of an automatic one and no switch to a reader', async () => {
    const wrapper = mount(PostSummary, { props: { postId, api: api(() => Promise.resolve(summary())) } })
    await flushPromises()

    expect(wrapper.find('[data-testid="post-summary"] h2').text()).toBe('Краткое содержание')
    expect(wrapper.find('[data-testid="post-summary-text"]').text()).toBe(
      'Автор рассказывает, как собрал теплицу.',
    )
    expect(wrapper.find('[data-testid="post-summary-mark"]').text()).toBe(
      'Краткое содержание создано автоматически',
    )
    expect(wrapper.find('[data-testid="post-summary-switch"]').exists()).toBe(false)
  })

  it('lets the author hide the summary at once and show it again', async () => {
    const calls$ = api(
      () => Promise.resolve(summary({ manageable: true })),
      (enabled) =>
        Promise.resolve(
          enabled
            ? summary({ manageable: true })
            : summary({ manageable: true, state: 'off', text: null, enabled: false }),
        ),
    )
    const wrapper = mount(PostSummary, { props: { postId, api: calls$ } })
    await flushPromises()

    await wrapper.find('[data-testid="post-summary-switch"]').trigger('click')
    await flushPromises()

    expect(calls$.switch).toHaveBeenCalledWith(postId, false)
    expect(wrapper.find('[data-testid="post-summary-text"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="post-summary-off"]').text()).toContain('читатели его не видят')
    expect(wrapper.find('[data-testid="post-summary-switch"]').text()).toBe('Показать краткое содержание')

    await wrapper.find('[data-testid="post-summary-switch"]').trigger('click')
    await flushPromises()
    expect(calls$.switch).toHaveBeenLastCalledWith(postId, true)
    expect(wrapper.find('[data-testid="post-summary-text"]').exists()).toBe(true)
  })

  it('tells the author when the switch was not saved', async () => {
    const wrapper = mount(PostSummary, {
      props: { postId, api: api(() => Promise.resolve(summary({ manageable: true }))) },
    })
    await flushPromises()

    await wrapper.find('[data-testid="post-summary-switch"]').trigger('click')
    await flushPromises()

    expect(wrapper.find('[data-testid="post-summary-switch-failed"]').attributes('role')).toBe('alert')
    expect(wrapper.find('[data-testid="post-summary-text"]').exists()).toBe(true)
  })

  it('shows the author that it is being written or failed', () => {
    const pending = mount(PostSummary, {
      props: {
        postId,
        shownState: { status: 'found', summary: summary({ manageable: true, state: 'pending', text: null }) },
      },
    })
    const failed = mount(PostSummary, {
      props: {
        postId,
        shownState: { status: 'found', summary: summary({ manageable: true, state: 'failed', text: null }) },
      },
    })

    expect(pending.find('[data-testid="post-summary-pending"]').exists()).toBe(true)
    expect(failed.find('[data-testid="post-summary-failed"]').text()).toContain('после правки поста')
  })
})

describe('summaryShown', () => {
  it('shows a reader only a written summary and the author every state but none', () => {
    expect(summaryShown(summary())).toBe(true)
    expect(summaryShown(summary({ state: 'none' }))).toBe(false)
    expect(summaryShown(summary({ state: 'pending' }))).toBe(false)
    expect(summaryShown(summary({ state: 'off', manageable: true }))).toBe(true)
    expect(summaryShown(summary({ state: 'none', manageable: true }))).toBe(false)
  })
})

describe('the summary calls', () => {
  it('read and switch through the API, and a failure is null', async () => {
    const fetch = vi.fn(async (request: Request) => {
      if (request.method === 'PUT') {
        expect(await request.json()).toEqual({ enabled: false })
        return Response.json(summary({ state: 'off', enabled: false, manageable: true, text: null }))
      }
      return request.url.includes('broken') ? new Response(null, { status: 502 }) : Response.json(summary())
    })
    const client = createApiClient({ baseUrl: 'http://api.test', fetch })

    expect((await loadPostSummary(client, postId))?.state).toBe('ready')
    expect((await switchPostSummary(client, postId, false))?.state).toBe('off')
    expect(await loadPostSummary(client, 'broken')).toBeNull()
    expect(fetch.mock.calls[0]![0].url).toBe(`http://api.test/api/v1/posts/${postId}/summary`)
  })
})
