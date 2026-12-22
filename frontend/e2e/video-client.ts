import { randomUUID } from 'node:crypto'
import type { APIRequestContext, Page } from '@playwright/test'
import { expect, signIn } from './fixtures'

// An author with an address and a realtime channel of their own in the fake API (e2e/fake-api.mjs), whose POST
// /__video-progress stands in for the workers host: for the specs of the «Видео» block and of the quick post's video.
export const api = 'http://127.0.0.1:3102'

export interface Client {
  address: string
  id: string
}

export function newClient(): Client {
  const octet = () => Math.floor(Math.random() * 254) + 1
  return { address: `10.${octet()}.${octet()}.${octet()}`, id: randomUUID() }
}

export async function signInAsClient(page: Page, client: Client): Promise<void> {
  await page.setExtraHTTPHeaders({ 'x-forwarded-for': client.address, 'x-e2e-client': client.id })
  await signIn(page)
}

// An event sent before the channel is up is lost, so the test waits for the tab's connection.
export async function connected(request: APIRequestContext, client: Client): Promise<void> {
  await expect
    .poll(async () => {
      const state = await (await request.get(`${api}/__realtime?client=${client.id}`)).json()
      return (state.connections as { open: boolean; handshake: boolean }[]).filter(
        (c) => c.open && c.handshake,
      ).length
    })
    .toBe(1)
}

/** The workers host moves the client's latest video to `state` and tells its tabs, unless `silent`. */
export async function processing(request: APIRequestContext, client: Client, state: Record<string, unknown>) {
  const response = await request.post(`${api}/__video-progress`, {
    headers: { 'x-forwarded-for': client.address },
    data: state,
  })
  expect(response.ok()).toBe(true)
}

// The start of an MP4: the media service tells a video by its `ftyp` box.
export const clip = {
  name: 'clip.mp4',
  mimeType: 'video/mp4',
  buffer: Buffer.concat([
    Buffer.from([0x00, 0x00, 0x00, 0x20]),
    Buffer.from('ftypisom', 'latin1'),
    Buffer.alloc(240),
  ]),
}
