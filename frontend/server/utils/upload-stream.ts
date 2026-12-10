// Passing an upload from the browser on to the API as a stream (#491, ADR-0135): the site's server never holds the file
// whole — a video may be 500 MB, and a few at once would exhaust the Nuxt process. The bytes are counted as they pass;
// past the limit the transfer to the API is broken off and the person hears that the file is too large.
import { mediaUploadOutcome, type MediaUpload, type UploadedMedia } from '../../api/media'

/** The body of an upload that counts its bytes; `exceeded()` is true once more than `maxBytes` came. */
export interface LimitedBody {
  stream: ReadableStream<Uint8Array>
  exceeded: () => boolean
}

/**
 * The chunks of `source` as a web stream, read only as fast as the reader takes them (no read-ahead), that errors as
 * soon as more than `maxBytes` came. The source is not destroyed then, so the site can still answer the browser.
 */
export function limitedBody(source: AsyncIterable<Uint8Array>, maxBytes: number): LimitedBody {
  const chunks = source[Symbol.asyncIterator]()
  let passed = 0
  const stream = new ReadableStream<Uint8Array>(
    {
      async pull(controller) {
        const { value, done } = await chunks.next()
        if (done) return controller.close()
        passed += value.byteLength
        if (passed > maxBytes) return controller.error(new Error('The upload is larger than the limit'))
        controller.enqueue(value)
      },
    },
    { highWaterMark: 0 },
  )
  return { stream, exceeded: () => passed > maxBytes }
}

export interface UploadForward {
  /** The API's POST /media address. */
  url: string
  /** The API call's own headers (the bearer token, the client address, the trace). */
  headers: Record<string, string>
  /** The browser's `content-type` with its multipart boundary, passed on unchanged. */
  contentType: string
  /** The browser's `content-length`, passed on when it came. */
  contentLength?: string
  body: AsyncIterable<Uint8Array>
  maxBytes: number
  fetch?: typeof globalThis.fetch
}

/** POST /media with the browser's multipart body streamed through; the outcome is what the form tells the person. */
export async function forwardUpload(upload: UploadForward): Promise<MediaUpload> {
  const body = limitedBody(upload.body, upload.maxBytes)
  const headers: Record<string, string> = {
    ...upload.headers,
    accept: 'application/json',
    'content-type': upload.contentType,
  }
  if (upload.contentLength) headers['content-length'] = upload.contentLength
  try {
    const response = await (upload.fetch ?? globalThis.fetch)(upload.url, {
      method: 'POST',
      headers,
      body: body.stream,
      // Node's fetch sends a stream only half-duplex: the whole request goes before the answer is read.
      duplex: 'half',
    } as RequestInit)
    if (body.exceeded()) return { status: 'too-large' }
    const media = response.ok ? ((await response.json()) as UploadedMedia) : undefined
    return mediaUploadOutcome(response.status, media)
  } catch {
    return body.exceeded() ? { status: 'too-large' } : { status: 'error' }
  }
}

/** An upload streamed through to another API route than POST /media: its status and body, or `too-large`. */
export async function forwardStream(
  upload: UploadForward,
): Promise<{ status: number; body: unknown } | { status: 'too-large' }> {
  const body = limitedBody(upload.body, upload.maxBytes)
  const headers: Record<string, string> = {
    ...upload.headers,
    accept: 'application/json',
    'content-type': upload.contentType,
  }
  if (upload.contentLength) headers['content-length'] = upload.contentLength
  try {
    const response = await (upload.fetch ?? globalThis.fetch)(upload.url, {
      method: 'POST',
      headers,
      body: body.stream,
      duplex: 'half',
    } as RequestInit)
    if (body.exceeded()) return { status: 'too-large' }
    return { status: response.status, body: await response.json().catch(() => null) }
  } catch {
    return body.exceeded() ? { status: 'too-large' } : { status: 0, body: null }
  }
}
