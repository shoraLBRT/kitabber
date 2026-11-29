// Polls in posts (E05-16, ADR-0146): `GET /api/v1/polls/{id}` reads the reader's vote and, once they voted (or wrote the
// post), the counts; `PUT …/vote` casts or replaces the one vote of the account, `DELETE …/vote` takes it back. The
// question and the options are in the post's document; only the votes come from here.
import type { ApiClient, components } from './client'

export type PollView = components['schemas']['PollView']

export type PollLookup = { status: 'found'; view: PollView } | { status: 'missing' } | { status: 'error' }

/** How a vote went: the poll after it, signed out, the server's refusal, or a failure. */
export type PollVoteResult =
  | { status: 'done'; view: PollView }
  | { status: 'unauthorized' }
  | { status: 'refused'; message: string }
  | { status: 'error' }

export async function loadPoll(client: ApiClient, id: string): Promise<PollLookup> {
  try {
    const { data, response } = await client.GET('/api/v1/polls/{id}', { params: { path: { id } } })
    if (response.status === 404 || response.status === 403) return { status: 'missing' }
    return data ? { status: 'found', view: data } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** Casts the vote for `options`, replacing an earlier one; no options takes the vote back. */
export async function votePoll(
  client: ApiClient,
  id: string,
  options: readonly string[],
): Promise<PollVoteResult> {
  try {
    const params = { path: { id } }
    const { data, error, response } =
      options.length === 0
        ? await client.DELETE('/api/v1/polls/{id}/vote', { params })
        : await client.PUT('/api/v1/polls/{id}/vote', { params, body: { options: [...options] } })
    if (response.status === 401) return { status: 'unauthorized' }
    if (data) return { status: 'done', view: data }
    const detail = (error as { detail?: unknown } | undefined)?.detail
    return response.status >= 400 && response.status < 500 && typeof detail === 'string'
      ? { status: 'refused', message: detail }
      : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** The share of every option for drawing, by option id; empty while the counts are hidden. */
export function pollShares(view: PollView | null): Record<string, { votes: number; percent: number }> {
  const shares: Record<string, { votes: number; percent: number }> = {}
  for (const option of view?.results?.options ?? [])
    shares[option.id] = { votes: option.votes, percent: option.percent }
  return shares
}
