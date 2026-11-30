// Which comments under a post are the person's own (E09-05, ADR-0059): they take «Редактировать» and «Удалить». The
// server asks GET /posts/{postId}/comments/mine with the person's access token (ADR-0018); the page gets the ids only,
// never the account. A guest, or an API that fails, has none: the menu of the own comments is then not shown. With
// them comes whether the person may write under the post (E05-24, ADR-0150), which the tree read in the browser,
// without the token, cannot tell; a guest gets nothing and the tree's answer stands. `postAuthor`: the person wrote the
// post, so the comments' menus offer «Закрепить» (E09-12, ADR-0167).
import { loadOwnComments, type CommentsClosed } from '~/api/comments'

export default defineEventHandler(
  async (event): Promise<{ ids: string[]; closed?: CommentsClosed | null; postAuthor?: boolean }> => {
    setResponseHeader(event, 'cache-control', 'private, no-store')
    const postId = getQuery(event).postId
    if (typeof postId !== 'string' || postId === '')
      throw createError({ statusCode: 400, message: 'The post is missing' })
    if (!event.context.auth) return { ids: [] }
    return loadOwnComments(ownApiClient(event), postId)
  },
)
