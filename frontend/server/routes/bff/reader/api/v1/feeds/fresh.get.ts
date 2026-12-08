// A page of «Свежее» as this reader (ADR-0223), with the threshold of the rating filter (ADR-0106).
import { isFreshRating } from '~/api/feeds'

export default defineEventHandler((event) => {
  const { minRating } = getQuery(event)
  const rating = minRating === undefined ? null : Number(minRating)
  if (!isFreshRating(rating)) throw createError({ statusCode: 400, message: 'Not a threshold' })
  const query = { ...readerCursorOf(event), ...(rating === null ? {} : { minRating: rating }) }
  return readerRead(event, (api) => api.GET('/api/v1/feeds/fresh', { params: { query }, parseAs: 'text' }))
})
