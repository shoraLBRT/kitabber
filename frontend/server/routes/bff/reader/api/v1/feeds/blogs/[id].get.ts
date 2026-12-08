// A page of the posts of a blog or a topic as this reader (ADR-0223).
export default defineEventHandler((event) => {
  const blogId = readerIdOf(event)
  return readerRead(event, (api) =>
    api.GET('/api/v1/feeds/blogs/{blogId}', {
      params: { path: { blogId }, query: readerCursorOf(event) },
      parseAs: 'text',
    }),
  )
})
