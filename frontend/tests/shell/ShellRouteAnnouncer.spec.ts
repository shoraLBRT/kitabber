// The announcer of a page change (E02-11, #604): what it says when the title of the new page comes late, changes with
// the query or belongs to a page already left. The real pages and the focus are in e2e/keyboard.spec.ts.
import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import ShellRouteAnnouncer from '../../components/shell/ShellRouteAnnouncer.vue'

type Move = (to: { path: string; hash: string }, from: { path: string }) => void

let wrapper: ReturnType<typeof mount>
let move: (path: string) => void
let finish: () => void

beforeEach(() => {
  vi.useFakeTimers()
  let path = '/new'
  let after: Move = () => {}
  vi.stubGlobal('useRouter', () => ({
    afterEach: (hook: Move) => {
      after = hook
      return () => {}
    },
  }))
  vi.stubGlobal('useNuxtApp', () => ({
    hook: (_: string, hook: () => void) => {
      finish = hook
      return () => {}
    },
  }))
  move = (to) => {
    after({ path: to, hash: '' }, { path })
    path = to
  }
  document.title = 'Свежее'
  wrapper = mount(ShellRouteAnnouncer)
})

afterEach(() => {
  wrapper.unmount()
  vi.unstubAllGlobals()
  vi.useRealTimers()
})

async function said(): Promise<string> {
  await vi.advanceTimersByTimeAsync(100)
  return wrapper.text()
}

describe('ShellRouteAnnouncer', () => {
  it('называет страницу ещё раз, когда её название пришло с данными', async () => {
    move('/books/1')
    document.title = 'Пост'
    finish()
    expect(await said()).toBe('Пост')
    document.title = 'Книги осени'
    expect(await said()).toBe('Книги осени')
  })

  it('не объявляет название, которое сменилось вместе с параметрами адреса', async () => {
    move('/rating')
    document.title = 'Рейтинг'
    finish()
    expect(await said()).toBe('Рейтинг')
    move('/rating')
    document.title = 'Рейтинг: книги'
    expect(await said()).toBe('Рейтинг')
  })

  it('не называет страницу, с которой уже ушли', async () => {
    move('/rating')
    document.title = 'Рейтинг'
    finish()
    move('/books/1')
    expect(await said()).toBe('')
  })
})
