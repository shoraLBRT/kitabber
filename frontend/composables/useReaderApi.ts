// The API client of a public read whose answer depends on the reader (ADR-0223): the feeds and the comments, where the
// API applies the reader's black list, hidden and viewed posts (ADR-0091, ADR-0119, ADR-0195). During server rendering
// `$api` already carries the token. In the browser it does not (ADR-0018), so a signed-in person's read goes through
// the site's server, which adds it (server/routes/bff/reader); a guest keeps asking the API directly. This is the only
// place that chooses: a page passes the client to the same load function either way. Asked at every read, so a change
// of the account is followed.
import { createApiClient, type ApiClient } from '../api/client'

/** The site's addresses that answer as the API does to this reader: the API's path follows it. */
export const readerApiBase = '/bff/reader'

let throughSite: ApiClient | undefined

export function useReaderApi(): () => ApiClient {
  const { $api } = useNuxtApp()
  const account = useAccount()
  return () =>
    import.meta.server || !account.value.signedIn
      ? $api
      : (throughSite ??= createApiClient({ baseUrl: readerApiBase }))
}
