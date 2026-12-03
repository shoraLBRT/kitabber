import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import TopicRemoveDialog from '../../components/post/TopicRemoveDialog.vue'
import { useToast } from '../../composables/useToast'
import {
  moderateTopicPost,
  removalProblem,
  topicModerationActionOf,
  type SanctionReason,
} from '../../api/topic-moderation'
import type { ApiClient } from '../../api/client'

// «Убрать из темы» (E11-09, ADR-0186): the dialog reads the reasons when it opens (loading, a failure with a retry),
// asks for a reason and, with «Другое», for words; sends them and closes, or keeps itself open when it failed. The
// calls the site's server makes and the actions it takes. The page against the fake API is in
// e2e/topic-moderation.spec.ts; the server's rules in TopicModerationApiTests.
const reasons: SanctionReason[] = [
  { code: 'spam', title: 'Спам и обман' },
  { code: 'other', title: 'Другое' },
]
const id = '0195f3a0-0000-7000-8000-0000000000c3'

let wrapper: ReturnType<typeof mount>
const mountDialog = (props: InstanceType<typeof TopicRemoveDialog>['$props']) => {
  wrapper = mount(TopicRemoveDialog, {
    props: { open: false, ...props },
    attachTo: document.body,
    global: { stubs: { teleport: true } },
  })
  return wrapper
}
const show = async () => {
  await wrapper.setProps({ open: true })
  await flushPromises()
}
const confirm = async () => {
  await wrapper.get('[data-testid="topic-remove-confirm"]').trigger('click')
  await flushPromises()
}

afterEach(() => {
  wrapper?.unmount()
  vi.restoreAllMocks()
  useToast().clear()
})

describe('TopicRemoveDialog', () => {
  it('asks for a reason, and for words with «Другое», then removes the post and closes', async () => {
    const remove = vi.fn().mockResolvedValue(true)
    mountDialog({ loadReasons: async () => reasons, remove })
    await show()
    expect(wrapper.findAll('option').map((option) => option.text())).toEqual([
      'Выберите причину',
      'Спам и обман',
      'Другое',
    ])

    await confirm()
    expect(wrapper.text()).toContain('Выберите причину.')
    await wrapper.get('select').setValue('other')
    await confirm()
    expect(wrapper.text()).toContain('С причиной «Другое» напишите, в чём дело.')
    expect(remove).not.toHaveBeenCalled()

    await wrapper.get('textarea').setValue('  Не по теме  ')
    await confirm()
    expect(remove).toHaveBeenCalledWith('other', 'Не по теме')
    expect(wrapper.emitted('update:open')?.at(-1)).toEqual([false])
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Пост убран из темы')
  })

  it('says so when the reasons could not be read, and reads them again', async () => {
    const loadReasons = vi.fn().mockResolvedValueOnce(null).mockResolvedValueOnce(reasons)
    mountDialog({ loadReasons, remove: vi.fn() })
    await show()
    expect(wrapper.get('[role="alert"]').text()).toBe('Не удалось загрузить причины. Попробуйте ещё раз.')
    expect(wrapper.get('[data-testid="topic-remove-confirm"]').attributes('disabled')).toBeDefined()

    await wrapper.get('.topic-remove__failed button').trigger('click')
    await flushPromises()
    expect(loadReasons).toHaveBeenCalledTimes(2)
    expect(wrapper.find('select').exists()).toBe(true)
  })

  it('stays open and says so when the server refused', async () => {
    mountDialog({ loadReasons: async () => reasons, remove: vi.fn().mockResolvedValue(false) })
    await show()
    await wrapper.get('select').setValue('spam')
    await confirm()
    expect(wrapper.emitted('update:open')).toBeUndefined()
    expect(useToast().toasts.map((toast) => toast.message)).toContain(
      'Не получилось: проверьте, что вы модератор этой темы',
    )
  })
})

describe('topic moderation calls', () => {
  it('takes only a known action with a post id from the browser', () => {
    expect(topicModerationActionOf({ action: 'pin', id })).toEqual({ action: 'pin', id })
    expect(topicModerationActionOf({ action: 'remove', id, reason: 'spam', note: '  ' })).toEqual({
      action: 'remove',
      id,
      reason: 'spam',
      note: null,
    })
    expect(topicModerationActionOf({ action: 'remove', id })).toBeNull()
    expect(topicModerationActionOf({ action: 'delete', id })).toBeNull()
    expect(topicModerationActionOf({ action: 'pin', id: '../admin' })).toBeNull()
    expect(topicModerationActionOf(null)).toBeNull()
  })

  it('checks the form as the API does', () => {
    expect(removalProblem('', '')).toBe('reason')
    expect(removalProblem('other', ' ')).toBe('note-missing')
    expect(removalProblem('spam', 'x'.repeat(1001))).toBe('note-long')
    expect(removalProblem('spam', '')).toBeNull()
  })

  it('sends the pin, the unpin and the removal to their addresses', async () => {
    const response = (status: number) => ({ response: { status } })
    const client = {
      PUT: vi.fn().mockResolvedValue(response(204)),
      DELETE: vi.fn().mockResolvedValue(response(204)),
      POST: vi.fn().mockResolvedValue(response(201)),
    } as unknown as ApiClient
    expect(await moderateTopicPost(client, { action: 'pin', id })).toBe(204)
    expect(client.PUT).toHaveBeenCalledWith('/api/v1/moderation/posts/{postId}/topic-pin', {
      params: { path: { postId: id } },
    })
    expect(await moderateTopicPost(client, { action: 'unpin', id })).toBe(204)
    expect(client.DELETE).toHaveBeenCalledWith('/api/v1/moderation/posts/{postId}/topic-pin', {
      params: { path: { postId: id } },
    })
    expect(await moderateTopicPost(client, { action: 'remove', id, reason: 'spam', note: null })).toBe(201)
    expect(client.POST).toHaveBeenCalledWith('/api/v1/moderation/posts/{postId}/sanctions/topic_removal', {
      params: { path: { postId: id } },
      body: { reason: 'spam', note: null },
    })
  })
})
