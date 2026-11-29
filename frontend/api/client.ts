// Typed API client (E01-08, ADR-0014). Types come only from api/schema.d.ts, which `pnpm run api:generate`
// builds from the OpenAPI snapshot backend/src/Api/openapi/v1.json; never write API request or response
// types by hand. tests/api-client.spec.ts fails when the file and the snapshot differ.
import createClient, { type ClientOptions } from 'openapi-fetch'
import type { paths } from './schema'
import { childTraceparent, newTraceContext, type TraceContext } from './trace'

export type { paths, components } from './schema'

/**
 * Paths in the schema already start with /api/v1, so baseUrl is the API origin ('' for the same origin).
 * Every request carries a W3C `traceparent` (E01-09, ADR-0015) in the trace that `trace` returns; without it each
 * request starts its own trace. plugins/api.ts gives server rendering one trace per page.
 */
export function createApiClient(options: ClientOptions = {}, trace: () => TraceContext = newTraceContext) {
  const client = createClient<paths>(options)
  client.use({
    onRequest({ request }) {
      request.headers.set('traceparent', childTraceparent(trace()))
      return request
    },
  })
  // Formulas (E05-26, ADR-0151) are drawn here, on the site's server, in every answer that holds a post's blocks: the
  // first render and every BFF answer carry the MathML, so a reader's browser never runs KaTeX. The browser build
  // drops this branch, and with it the import of KaTeX.
  if (import.meta.server) {
    client.use({
      async onResponse({ response }) {
        const { withRenderedFormulas } = await import('../utils/formula-render')
        return withRenderedFormulas(response)
      },
    })
  }
  return client
}

export type ApiClient = ReturnType<typeof createApiClient>
