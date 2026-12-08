// A page of the top of a period as this reader (ADR-0223).
import { isTopPeriod } from '~/api/feeds'

export default defineEventHandler((event) => {
  const period = getRouterParam(event, 'period')
  if (!isTopPeriod(period)) throw createError({ statusCode: 404, message: 'No such period' })
  return readerRead(event, (api) =>
    api.GET('/api/v1/feeds/top/{period}', {
      params: { path: { period }, query: readerCursorOf(event) },
      parseAs: 'text',
    }),
  )
})
