// A page of «Популярное» as this reader (ADR-0223).
export default defineEventHandler((event) =>
  readerRead(event, (api) =>
    api.GET('/api/v1/feeds/popular', { params: { query: readerCursorOf(event) }, parseAs: 'text' }),
  ),
)
