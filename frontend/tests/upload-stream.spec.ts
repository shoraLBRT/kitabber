// @vitest-environment node
import { createServer, type IncomingMessage, type Server } from 'node:http'
import type { AddressInfo } from 'node:net'
import { afterEach, describe, expect, it } from 'vitest'
import { forwardUpload, limitedBody } from '../server/utils/upload-stream'

// Uploads go through the site's server as a stream (#491): the file is never held whole, the limit breaks it off.
const mib = 1024 * 1024
const media = {
  id: 'm1',
  kind: 'video',
  contentType: 'video/mp4',
  size: 3,
  fileName: 'clip.mp4',
  createdAt: '2026-11-29T00:00:00Z',
  preview: null,
}

/** `count` chunks of `size` bytes made one at a time, as a request body arrives; `made()` is how many were made. */
function chunks(count: number, size: number) {
  let made = 0
  async function* generate() {
    for (let index = 0; index < count; index++) {
      made++
      yield new Uint8Array(size).fill(index % 251)
    }
  }
  return { source: generate(), made: () => made }
}

async function readAll(stream: ReadableStream<Uint8Array>): Promise<number> {
  let total = 0
  for await (const chunk of stream as unknown as AsyncIterable<Uint8Array>) total += chunk.byteLength
  return total
}

describe('limitedBody', () => {
  it('passes the bytes through unchanged under the limit', async () => {
    const body = limitedBody(chunks(3, 10).source, 30)
    expect(await readAll(body.stream)).toBe(30)
    expect(body.exceeded()).toBe(false)
  })

  it('errors as soon as the bytes pass the limit and reads no further', async () => {
    const input = chunks(10, 10)
    const body = limitedBody(input.source, 25)
    await expect(readAll(body.stream)).rejects.toThrow('larger than the limit')
    expect(body.exceeded()).toBe(true)
    expect(input.made()).toBe(3)
  })

  it('reads the source only as fast as the reader takes it', async () => {
    const input = chunks(256, mib)
    const reader = limitedBody(input.source, 512 * mib).stream.getReader()
    for (let taken = 1; taken <= 256; taken++) {
      await reader.read()
      // At most the chunk being handed over is ahead of the reader: nothing piles up in memory.
      expect(input.made() - taken).toBeLessThanOrEqual(1)
    }
    expect((await reader.read()).done).toBe(true)
  })
})

describe('forwardUpload', () => {
  it('sends the body to the API as a stream with the browser’s content type', async () => {
    let sent: RequestInit | undefined
    const outcome = await forwardUpload({
      url: 'http://api/api/v1/media',
      headers: { authorization: 'Bearer t' },
      contentType: 'multipart/form-data; boundary=b',
      contentLength: '30',
      body: chunks(3, 10).source,
      maxBytes: 100,
      fetch: async (_url, init) => {
        sent = init
        expect(init?.body).toBeInstanceOf(ReadableStream)
        expect(await readAll(init!.body as ReadableStream<Uint8Array>)).toBe(30)
        return Response.json(media, { status: 201 })
      },
    })
    expect(outcome).toEqual({ status: 'uploaded', media })
    expect(sent?.headers).toMatchObject({
      authorization: 'Bearer t',
      'content-type': 'multipart/form-data; boundary=b',
      'content-length': '30',
    })
    expect((sent as { duplex?: string }).duplex).toBe('half')
  })

  it('answers too-large when the body passes the limit on the way', async () => {
    const outcome = await forwardUpload({
      url: 'http://api/api/v1/media',
      headers: {},
      contentType: 'multipart/form-data; boundary=b',
      body: chunks(10, 10).source,
      maxBytes: 25,
      fetch: async (_url, init) => {
        await readAll(init!.body as ReadableStream<Uint8Array>)
        return Response.json(media, { status: 201 })
      },
    })
    expect(outcome).toEqual({ status: 'too-large' })
  })

  it('tells the API’s refusals apart', async () => {
    const answering = (status: number) =>
      forwardUpload({
        url: 'http://api/api/v1/media',
        headers: {},
        contentType: 'multipart/form-data; boundary=b',
        body: chunks(1, 1).source,
        maxBytes: 10,
        fetch: async () => new Response(null, { status }),
      })
    expect(await answering(415)).toEqual({ status: 'unsupported' })
    expect(await answering(413)).toEqual({ status: 'too-large' })
    expect(await answering(401)).toEqual({ status: 'unauthorized' })
    expect(await answering(500)).toEqual({ status: 'error' })
  })

  describe('through a real connection', () => {
    let server: Server | undefined
    afterEach(() => server?.close())

    async function api(handle: (request: IncomingMessage) => Promise<Response>): Promise<string> {
      server = createServer(async (request, response) => {
        const answer = await handle(request)
        response.writeHead(answer.status, { 'content-type': 'application/json' })
        response.end(await answer.text())
      })
      await new Promise<void>((resolve) => server!.listen(0, '127.0.0.1', resolve))
      return `http://127.0.0.1:${(server.address() as AddressInfo).port}/api/v1/media`
    }

    it('delivers every byte with the declared length', async () => {
      let received = 0
      let length: string | undefined
      const url = await api(async (request) => {
        length = request.headers['content-length']
        for await (const chunk of request) received += (chunk as Buffer).byteLength
        return Response.json(media, { status: 201 })
      })
      const outcome = await forwardUpload({
        url,
        headers: {},
        contentType: 'multipart/form-data; boundary=b',
        contentLength: String(8 * mib),
        body: chunks(8, mib).source,
        maxBytes: 9 * mib,
      })
      expect(outcome).toEqual({ status: 'uploaded', media })
      expect(received).toBe(8 * mib)
      expect(length).toBe(String(8 * mib))
    })

    it('breaks the transfer off past the limit', async () => {
      let received = 0
      const url = await api(async (request) => {
        try {
          for await (const chunk of request) received += (chunk as Buffer).byteLength
        } catch {
          // The site broke the transfer off.
        }
        return Response.json(media, { status: 201 })
      })
      const outcome = await forwardUpload({
        url,
        headers: {},
        contentType: 'multipart/form-data; boundary=b',
        body: chunks(8, mib).source,
        maxBytes: 2 * mib,
      })
      expect(outcome).toEqual({ status: 'too-large' })
      expect(received).toBeLessThanOrEqual(2 * mib)
    })
  })
})
