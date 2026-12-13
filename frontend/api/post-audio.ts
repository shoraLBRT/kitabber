// The reading of a long post aloud (E17-12, ADR-0272): the reader gets a player above the text with the mark that the
// voice is synthesised; its author also sees whether it is being made or failed, and turns it off or on. The author's
// calls need the person's access token, which only the site's server holds (ADR-0018), so the browser goes through
// /bff/post-audio (server/routes/bff/post-audio.*.ts); a guest's read goes the same way without a token.
import type { ApiClient } from './client'
import type { components } from './schema'

export type PostAudio = components['schemas']['PostAudioView']

/** What the player block shows: the read's own states and the API's answer. */
export type PostAudioState =
  { status: 'loading' } | { status: 'error' } | { status: 'found'; audio: PostAudio }

/** GET /posts/{id}/audio: the reading, or null when it could not be read. */
export async function loadPostAudio(client: ApiClient, postId: string): Promise<PostAudio | null> {
  try {
    const { data } = await client.GET('/api/v1/posts/{id}/audio', { params: { path: { id: postId } } })
    return data ?? null
  } catch {
    return null
  }
}

/** PUT /posts/{id}/audio: the author's switch; the reading as it now is, or null when it was not saved. */
export async function switchPostAudio(
  client: ApiClient,
  postId: string,
  enabled: boolean,
): Promise<PostAudio | null> {
  try {
    const { data } = await client.PUT('/api/v1/posts/{id}/audio', {
      params: { path: { id: postId } },
      body: { enabled },
    })
    return data ?? null
  } catch {
    return null
  }
}

export interface PostAudioApi {
  load(postId: string): Promise<PostAudio | null>
  switch(postId: string, enabled: boolean): Promise<PostAudio | null>
}

/** The browser's calls, through the site's server. */
export function postAudioApi(): PostAudioApi {
  const path = '/bff/post-audio'
  // A failed call, a thrown one too, is null: the block shows the error.
  const call = async (run: () => Promise<PostAudio>) => {
    try {
      return await run()
    } catch {
      return null
    }
  }
  return {
    load: (id) => call(() => $fetch<PostAudio>(path, { query: { id } })),
    switch: (id, enabled) => call(() => $fetch<PostAudio>(path, { method: 'PUT', body: { id, enabled } })),
  }
}

/** Whether the block has anything to show: a reader sees only a ready player, its author every state but «none». */
export function audioShown(audio: PostAudio): boolean {
  return (audio.state === 'ready' && Boolean(audio.url)) || (audio.manageable && audio.state !== 'none')
}
