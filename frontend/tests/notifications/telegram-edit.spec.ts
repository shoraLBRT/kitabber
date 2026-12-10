// E19-11 (#237, ADR-0254): an edit of a channel's post offered to its author — the row is from «Telegram», says that
// the author's text is kept, and leads to the post.
import { describe, expect, it } from 'vitest'
import { actionText, actorName, notificationLink, type Notification } from '../../api/notifications'

const post = '0195f3a0-0000-7000-8000-00000000e237'

const edit: Notification = {
  id: 'e1',
  type: 'telegram_post_edit',
  actor: { accountId: 'a1', blogId: 'b1', name: 'Анна', nickname: 'anna', avatarSources: [] },
  postId: post,
  commentId: null,
  reactionKind: null,
  blogId: 'b1',
  createdAt: '2026-12-10T10:00:00Z',
  read: false,
  group: 'e1',
  actorCount: 1,
}

describe('an offered edit of a channel post', () => {
  it('comes from Telegram and leads to the post', () => {
    expect(actorName(edit)).toBe('Telegram')
    expect(actionText(edit)).toContain('пост изменён в канале')
    expect(notificationLink(edit)).toBe(`/u/-/${post}`)
  })
})
