// The branch of a comment as this reader (ADR-0223): the authors they blocked come marked (ADR-0091).
export default defineEventHandler((event) => {
  const id = readerIdOf(event)
  const query = { levels: readerLevelsOf(event) }
  return readerRead(event, (api) =>
    api.GET('/api/v1/comments/{id}/branch', { params: { path: { id }, query }, parseAs: 'text' }),
  )
})
