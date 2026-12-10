import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import CommentTree from '../../components/comments/CommentTree.vue'
import GuestErasureDialog from '../../components/comments/GuestErasureDialog.vue'
import { commentModerationActionOf, moderateComment } from '../../api/comment-moderation'
import type { ApiClient } from '../../api/client'
import { useToast } from '../../composables/useToast'
import { commentMenuItems } from '../../utils/comment-menu'
import { comment } from './factory'

// A guest comment erased on its author's request (E19-18, FR-TG-6, ADR-0256): only a moderator of the platform has the
// item and only on a guest comment; the dialog asks where the request came from; the site's server passes the erasure
// on. The server's rules are in CommentSanctionApiTests, the page against the fake API in e2e/comment-sanctions.spec.ts.
const id = '0195f3a0-0000-7000-8000-0000000000e2'
const guest = () => ({
  ...comment('1', null, 1, 0, 'a2'),
  kind: 'guest' as const,
  authorAccountId: null,
  guest: { name: 'Иван', url: null },
})

let wrapper: ReturnType<typeof mount> | undefined

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  useToast().clear()
})

describe('«Удалить по запросу автора»', () => {
  const ids = (...args: Parameters<typeof commentMenuItems>) => commentMenuItems(...args).map((i) => i.id)

  it('stands on a guest comment for a moderator of the platform only', () => {
    expect(ids(guest(), false, 0, false, false, null, false, true, true)).toContain('moderate-erase')
    expect(ids(guest(), false, 0, false, false, null, false, true, false)).not.toContain('moderate-erase')
    expect(
      ids(comment('1', null, 1, 0, 'a2'), false, 0, false, false, null, false, true, true),
    ).not.toContain('moderate-erase')
    expect(ids({ ...guest(), deleted: true }, false, 0, false, false, null, false, true, true)).toEqual([])
  })

  it('asks the page for the erasure of the comment chosen', async () => {
    wrapper = mount(CommentTree, {
      props: {
        postId: 'p1',
        signedIn: true,
        state: { status: 'found', comments: [guest()], maxDepth: 8 },
        authors: new Map(),
        branches: {},
        moderator: true,
        erasesGuests: true,
      },
      attachTo: document.body,
      global: { stubs: { NuxtLink: { template: '<a><slot /></a>' }, teleport: true } },
    })
    await wrapper.get('button[aria-label="Меню комментария"]').trigger('click')
    const item = wrapper
      .findAll('[role="menuitem"]')
      .find((found) => found.text() === 'Удалить по запросу автора')
    await item!.trigger('click')
    await flushPromises()
    expect(wrapper.emitted('moderate')).toEqual([['1', 'guest_erasure']])
  })

  it('asks where the request came from, then erases and closes', async () => {
    const erase = vi.fn().mockResolvedValueOnce(false).mockResolvedValueOnce(true)
    wrapper = mount(GuestErasureDialog, {
      props: { open: false, erase },
      attachTo: document.body,
      global: { stubs: { teleport: true } },
    })
    await wrapper.setProps({ open: true })
    await flushPromises()
    expect(wrapper.text()).toContain('сотрутся насовсем')
    const confirm = () => wrapper!.get('[data-testid="guest-erasure-confirm"]').trigger('click')

    await confirm()
    expect(wrapper.text()).toContain('Напишите, откуда пришёл запрос.')
    expect(erase).not.toHaveBeenCalled()

    await wrapper.get('textarea').setValue('  Письмо от 10.12  ')
    await confirm()
    await flushPromises()
    expect(useToast().toasts.map((t) => t.message)).toContain(
      'Не получилось. Возможно, комментарий уже удалён или скрыт: обновите страницу.',
    )

    await confirm()
    await flushPromises()
    expect(erase).toHaveBeenLastCalledWith('Письмо от 10.12')
    expect(wrapper.emitted('update:open')).toContainEqual([false])
    expect(useToast().toasts.map((t) => t.message)).toContain('Комментарий удалён по запросу автора')
  })

  it('goes through the site’s server with a note only', async () => {
    expect(commentModerationActionOf({ action: 'erase', id, note: ' письмо ' })).toEqual({
      action: 'erase',
      id,
      note: 'письмо',
    })
    for (const wrong of [
      { action: 'erase', id, note: ' ' },
      { action: 'erase', id, note: 'x'.repeat(1001) },
      { action: 'erase', id: '../posts', note: 'письмо' },
    ])
      expect(commentModerationActionOf(wrong)).toBeNull()

    const POST = vi.fn(async () => ({ response: { status: 204 } }))
    const client = { POST } as unknown as ApiClient
    expect(await moderateComment(client, { action: 'erase', id, note: 'письмо' })).toBe(204)
    expect(POST).toHaveBeenCalledWith('/api/v1/moderation/comments/{commentId}/guest-erasure', {
      params: { path: { commentId: id } },
      body: { note: 'письмо' },
    })
  })
})
