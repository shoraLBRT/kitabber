import { flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { TelegramAnnouncement, TelegramAnnouncementApi } from '../../api/telegram-announcement'
import TelegramAnnounceDialog from '../../components/post/TelegramAnnounceDialog.vue'
import { useToast } from '../../composables/useToast'
import { noPostMenuFeatures, postMenuItems } from '../../utils/post-menu'

// «Анонсировать в Telegram» (E19-19, FR-TG-8, ADR-0257): the author's channels with announcements on, the one action
// that announces the post in them, its states — loading, empty, error — and the words of a refusal. The rules themselves
// are checked by the backend (TelegramAnnouncementApiTests); the whole way in both profiles is in
// e2e/telegram-announce.spec.ts.
const postId = '0195f3a0-0000-7000-8000-0000000000c1'
const ready: TelegramAnnouncement = {
  announceable: true,
  channels: [
    {
      channel: '-1001',
      url: 'https://t.me/sadovnik',
      status: 'ready',
      failure: null,
      messageUrl: null,
      sentAt: null,
    },
  ],
}
const sent: TelegramAnnouncement = {
  announceable: true,
  channels: [
    {
      channel: '-1001',
      url: 'https://t.me/sadovnik',
      status: 'sending',
      failure: null,
      messageUrl: null,
      sentAt: null,
    },
  ],
}

function calls(
  load: { status: number; body?: unknown },
  announce: { status: number; body?: unknown } = { status: 202, body: sent },
) {
  return {
    load: vi.fn(async () => load),
    announce: vi.fn(async () => announce),
  } satisfies TelegramAnnouncementApi
}

let wrapper: VueWrapper | undefined
beforeEach(() => {
  useToast().clear()
  document.body.innerHTML = '<div id="teleports"></div>'
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
})

const el = (testid: string) => document.querySelector<HTMLElement>(`[data-testid="${testid}"]`)
const text = () => document.body.textContent ?? ''

async function openDialog(api: TelegramAnnouncementApi) {
  wrapper = mount(TelegramAnnounceDialog, {
    props: { postId, api, open: false },
    attachTo: document.body,
    global: { stubs: { NuxtLink: { template: '<a><slot /></a>' } } },
  })
  await wrapper.setProps({ open: true })
  await flushPromises()
}

describe('TelegramAnnounceDialog', () => {
  it('announces the post in the channels with one action', async () => {
    const api = calls({ status: 200, body: ready })
    await openDialog(api)

    expect(el('telegram-announce-channel')!.textContent).toContain('t.me/sadovnik')
    expect(text()).toContain('Ещё не анонсирован')
    el('telegram-announce-submit')!.click()
    await flushPromises()

    expect(api.announce).toHaveBeenCalledWith(postId)
    expect(text()).toContain('Отправляется')
    expect(el('telegram-announce-submit')).toBeNull()
    expect(useToast().toasts.map((t) => t.message)).toContain('Анонс отправлен')
  })

  it('shows a sent announcement with its message and a failed one with its reason', async () => {
    await openDialog(
      calls({
        status: 200,
        body: {
          announceable: true,
          channels: [
            { ...ready.channels[0]!, status: 'sent', messageUrl: 'https://t.me/sadovnik/500' },
            {
              channel: '-1002',
              url: null,
              status: 'failed',
              failure: 'no_access',
              messageUrl: null,
              sentAt: null,
            },
          ],
        },
      }),
    )

    expect(
      (document.querySelector('a[href="https://t.me/sadovnik/500"]') as HTMLAnchorElement).textContent,
    ).toContain('Открыть анонс')
    expect(text()).toContain('сделайте его администратором')
    expect(el('telegram-announce-submit')!.textContent).toContain('Повторить')
  })

  it('says where to turn the announcements on when no channel has them', async () => {
    await openDialog(calls({ status: 200, body: { announceable: true, channels: [] } }))

    expect(el('telegram-announce-empty')!.textContent).toContain('Включите их в настройках канала')
    expect(el('telegram-announce-submit')).toBeNull()
  })

  it('says when the channels could not be read', async () => {
    await openDialog(calls({ status: 0 }))

    expect(text()).toContain('Не удалось загрузить каналы')
  })

  it('keeps the refusal in words', async () => {
    await openDialog(
      calls(
        { status: 200, body: ready },
        { status: 409, body: { status: 409, code: 'post_not_announceable' } },
      ),
    )

    el('telegram-announce-submit')!.click()
    await flushPromises()

    expect(el('telegram-announce-error')!.textContent).toContain('только опубликованный пост')
  })
})

describe('the «…» menu', () => {
  it('offers «Анонсировать в Telegram» to the author only when asked to', () => {
    const ids = (own: boolean, announce: boolean) =>
      postMenuItems(
        own,
        noPostMenuFeatures,
        false,
        false,
        null,
        false,
        false,
        false,
        false,
        null,
        null,
        false,
        false,
        announce,
      ).map((item) => item.id)
    expect(ids(true, true)).toEqual(['announce', 'delete'])
    expect(ids(true, false)).toEqual(['delete'])
    expect(ids(false, true)).toEqual(['copy-link'])
  })
})
