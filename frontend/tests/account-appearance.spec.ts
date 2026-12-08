// @vitest-environment node
// E02-08 (#199, ADR-0210) and E02-09 (#212, ADR-0230): the site's server remembers the theme, the reading font and the
// text size of an account for the pages it renders and asks the API only for what it does not remember.
import { createStorage } from 'unstorage'
import { describe, expect, it, vi } from 'vitest'
import {
  accountAppearance,
  appearanceTtlSeconds,
  rememberAppearance,
} from '../server/utils/account-appearance'

const account = '0195f3a0-0000-7000-8000-000000000001'
const other = '0195f3a0-0000-7000-8000-000000000002'
const dark = { theme: 'dark', readingFont: 'serif', readingSize: 'large' }
const light = { theme: 'light', readingFont: 'sans', readingSize: 'medium' }

describe('the account’s appearance on the server', () => {
  it('is asked of the API once and then remembered', async () => {
    const storage = createStorage()
    const load = vi.fn(async () => dark)
    expect(await accountAppearance(storage, account, load)).toEqual(dark)
    expect(await accountAppearance(storage, account, load)).toEqual(dark)
    expect(load).toHaveBeenCalledTimes(1)
  })

  it('is the last one saved from any device, and each account has its own', async () => {
    const storage = createStorage()
    await rememberAppearance(storage, account, dark)
    await rememberAppearance(storage, account.toUpperCase(), { theme: 'system' })
    const load = vi.fn(async () => light)
    expect(await accountAppearance(storage, account, load)).toEqual({ ...dark, theme: 'system' })
    expect(load).not.toHaveBeenCalled()
    expect(await accountAppearance(storage, other, load)).toEqual(light)
  })

  it('keeps settings saved one by one, whatever the order', async () => {
    const storage = createStorage()
    await rememberAppearance(storage, account, light)
    await Promise.all([
      rememberAppearance(storage, account, { readingSize: 'xlarge' }),
      rememberAppearance(storage, account, { readingFont: 'serif', readingSize: undefined }),
      rememberAppearance(storage, account, { theme: 'dark' }),
    ])
    expect(await accountAppearance(storage, account, async () => null)).toEqual({
      theme: 'dark',
      readingFont: 'serif',
      readingSize: 'xlarge',
    })
  })

  it('asks the API when only the theme is remembered, and does with the theme when it does not answer', async () => {
    const storage = createStorage()
    await storage.setItem(`theme:${account}`, 'dark')
    expect(await accountAppearance(storage, account, async () => undefined)).toEqual({ theme: 'dark' })
    expect(await accountAppearance(storage, account, async () => dark)).toEqual(dark)
  })

  it('is unknown when the API does not answer, and the next page asks again', async () => {
    const storage = createStorage()
    expect(await accountAppearance(storage, account, async () => undefined)).toBeNull()
    expect(await accountAppearance(storage, account, async () => light)).toEqual(light)
  })

  it('remembers known values only, for a limited time', async () => {
    const storage = createStorage()
    const setItem = vi.spyOn(storage, 'setItem')
    await rememberAppearance(storage, account, { theme: 'purple', readingFont: 'comic', readingSize: '40px' })
    expect(setItem).not.toHaveBeenCalled()
    await rememberAppearance(storage, account, { theme: 'dark', readingSize: 'small' })
    const ttl = { ttl: appearanceTtlSeconds }
    expect(setItem.mock.calls).toEqual([
      [`theme:${account}`, 'dark', ttl],
      [`reading-size:${account}`, 'small', ttl],
    ])
  })

  it('does without the storage', async () => {
    const storage = createStorage()
    vi.spyOn(storage, 'getItem').mockRejectedValue(new Error('down'))
    vi.spyOn(storage, 'setItem').mockRejectedValue(new Error('down'))
    expect(await accountAppearance(storage, account, async () => dark)).toEqual(dark)
  })
})
