// @vitest-environment node
// E17-03 (#198, ADR-0209): the offline page says what happened, loads nothing and runs only its own script.
import { createHash } from 'node:crypto'
import { expect, it } from 'vitest'
import brand from '../../../brand/brand.json'
import { offlinePage, offlinePageCsp, offlinePageVersion } from '../../server/utils/offline-page'

it('says in Russian that there is no connection and offers to try again', () => {
  expect(offlinePage).toContain('<html lang="ru">')
  expect(offlinePage).toContain('<h1>Нет подключения</h1>')
  expect(offlinePage).toContain('Проверьте интернет')
  expect(offlinePage).toContain('<a href="">Повторить</a>')
  expect(offlinePage).toContain(brand.name)
})

it('needs nothing from the network', () => {
  const addresses = [...offlinePage.matchAll(/(?:src|href)="([^"]*)"/g)].map(([, address]) => address!)
  expect(addresses.filter((address) => address !== '' && !address.startsWith('data:'))).toEqual([])
  expect(offlinePage).not.toMatch(/url\(|@import/)
})

it('allows its one script by hash and no other', () => {
  const scripts = [...offlinePage.matchAll(/<script>([\s\S]*?)<\/script>/g)].map(([, script]) => script!)
  expect(scripts).toHaveLength(1)
  const hash = createHash('sha256').update(scripts[0]!).digest('base64')
  expect(offlinePageCsp).toContain(`script-src 'sha256-${hash}';`)
  expect(offlinePageCsp).toContain("default-src 'none'")
  expect(offlinePageVersion).toMatch(/^[0-9a-f]{16}$/)
})
