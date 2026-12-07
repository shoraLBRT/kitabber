// @vitest-environment node
// E02-08 (#199, ADR-0210): the site's server remembers the theme of an account for the pages it renders and asks the
// API only when it remembers none.
import { createStorage } from 'unstorage'
import { describe, expect, it, vi } from 'vitest'
import { accountTheme, rememberTheme, themeTtlSeconds } from '../server/utils/account-theme'

const account = '0195f3a0-0000-7000-8000-000000000001'
const other = '0195f3a0-0000-7000-8000-000000000002'

describe('the account’s theme on the server', () => {
  it('is asked of the API once and then remembered', async () => {
    const storage = createStorage()
    const load = vi.fn(async () => 'dark')
    expect(await accountTheme(storage, account, load)).toBe('dark')
    expect(await accountTheme(storage, account, load)).toBe('dark')
    expect(load).toHaveBeenCalledTimes(1)
  })

  it('is the last one saved from any device, and each account has its own', async () => {
    const storage = createStorage()
    await rememberTheme(storage, account, 'dark')
    await rememberTheme(storage, account.toUpperCase(), 'system')
    const load = vi.fn(async () => 'light')
    expect(await accountTheme(storage, account, load)).toBe('system')
    expect(load).not.toHaveBeenCalled()
    expect(await accountTheme(storage, other, load)).toBe('light')
  })

  it('is unknown when the API does not answer, and the next page asks again', async () => {
    const storage = createStorage()
    expect(await accountTheme(storage, account, async () => undefined)).toBeNull()
    expect(await accountTheme(storage, account, async () => 'light')).toBe('light')
  })

  it('remembers known themes only, for a limited time', async () => {
    const storage = createStorage()
    const setItem = vi.spyOn(storage, 'setItem')
    await rememberTheme(storage, account, 'purple')
    expect(setItem).not.toHaveBeenCalled()
    await rememberTheme(storage, account, 'dark')
    expect(setItem).toHaveBeenCalledWith(`theme:${account}`, 'dark', { ttl: themeTtlSeconds })
  })

  it('does without the storage', async () => {
    const storage = createStorage()
    vi.spyOn(storage, 'getItem').mockRejectedValue(new Error('down'))
    vi.spyOn(storage, 'setItem').mockRejectedValue(new Error('down'))
    expect(await accountTheme(storage, account, async () => 'dark')).toBe('dark')
  })
})
