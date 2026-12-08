// The comments under a post as this reader (ADR-0223): the authors they blocked come marked (ADR-0091).
import { isCommentSort } from '~/api/comments'

export default defineEventHandler((event) => {
  const postId = readerIdOf(event)
  const { sort } = getQuery(event)
  if (!isCommentSort(sort)) throw createError({ statusCode: 400, message: 'Not an order of comments' })
  const query = { levels: readerLevelsOf(event), sort }
  return readerRead(event, (api) =>
    api.GET('/api/v1/posts/{postId}/comments', { params: { path: { postId }, query }, parseAs: 'text' }),
  )
})
