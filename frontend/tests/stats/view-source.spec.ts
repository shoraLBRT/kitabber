import { describe, expect, it } from 'vitest'
import { viewSource } from '../../utils/view-source'

// Where the reader of a post came from (E16-19, ADR-0251): the previous page of the app or, on a first load, the host of
// the referrer, reduced to a kind of page.
const origin = 'https://example.test'

describe('viewSource', () => {
  it('names the kind of the previous page of the app', () => {
    expect(viewSource('/', '', origin)).toBe('feed')
    expect(viewSource('/new', '', origin)).toBe('feed')
    expect(viewSource('/popular?sort=day', '', origin)).toBe('feed')
    expect(viewSource('/top/week', '', origin)).toBe('feed')
    expect(viewSource('/tags/книги', '', origin)).toBe('feed')
    expect(viewSource('/u/anna', '', origin)).toBe('blog')
    expect(viewSource('/books', '', origin)).toBe('blog')
    expect(viewSource('/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet', '', origin)).toBe('post')
    expect(viewSource('/books/0195f3a0-0000-7000-8000-0000000000c3', '', origin)).toBe('post')
    expect(viewSource('/search?q=коты', '', origin)).toBe('search')
    expect(viewSource('/notifications', '', origin)).toBe('site')
  })

  it('on a first load, looks only at the host the browser came from', () => {
    expect(viewSource(null, '', origin)).toBe('direct')
    expect(viewSource(null, 'https://t.me/zapiski/42', origin)).toBe('telegram')
    expect(viewSource(null, 'https://web.telegram.org/k/', origin)).toBe('telegram')
    expect(viewSource(null, 'android-app://org.telegram.messenger/', origin)).toBe('telegram')
    expect(viewSource(null, 'https://yandex.ru/search/?text=коты', origin)).toBe('external')
    expect(viewSource(null, `${origin}/my`, origin)).toBe('feed')
    expect(viewSource(null, 'not a url', origin)).toBe('external')
  })
})
