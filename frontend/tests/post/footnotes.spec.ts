import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import PostBlocks from '../../components/post/PostBlocks.vue'
import { cleanInlineHtml } from '../../utils/inline-html'
import { footnoteSources, numberedFootnotes } from '../../utils/footnotes'
import { viewBlocks } from '../../utils/post-blocks'
import { postArticle, postJsonLd } from '../../utils/post-json-ld'

// E05-27, ADR-0152: the reader's page numbers footnotes by the order of their markers, links each marker to its
// footnote and back, and gives the sources with an address to schema.org as the Article's `citation`.

const A = '0198c0de-1111-7222-8333-944455556661'
const B = '0198c0de-1111-7222-8333-944455556662'
const C = '0198c0de-1111-7222-8333-944455556663'
const marker = (id: string) => `<sup data-footnote="${id}"></sup>`

const post = (items: { id: string; text: string; url: string }[], ...texts: string[]) => ({
  version: 1,
  blocks: [
    ...texts.map((text, index) => ({ id: `p${index}`, type: 'paragraph', data: { text } })),
    { id: 'n', type: 'footnotes', data: { items } },
  ],
})

const sample = post(
  [
    { id: A, text: 'Первая <b>книга</b>', url: 'https://example.test/a' },
    { id: B, text: 'Пояснение', url: '' },
    { id: C, text: 'Ничья', url: 'https://example.test/c' },
  ],
  `Раз${marker(B)} и два${marker(A)}`,
  `Снова${marker(B)}, и без записи${marker('0198c0de-1111-7222-8333-944455556669')}.`,
)

describe('footnotes on the page', () => {
  it('are numbered by their first markers; a marker without an entry and an unused entry are not drawn', () => {
    expect(numberedFootnotes(sample).map((entry) => entry.id)).toEqual([B, A])
    const [first, second, list] = viewBlocks(sample)
    expect(first).toMatchObject({ kind: 'paragraph' })
    const html = (first as { html: string }).html
    expect(html).toContain(
      '<a href="#fn-1" id="fnref-1" role="doc-noteref" aria-label="Сноска 1" aria-describedby="fn-1">1</a>',
    )
    expect(html).toContain('<a href="#fn-2" id="fnref-2"')
    // A marker used again has an id of its own; its footnote's back link goes to the first.
    expect((second as { html: string }).html).toBe(
      'Снова<sup class="footnote-ref"><a href="#fn-1" id="fnref-1-2" role="doc-noteref" aria-label="Сноска 1" aria-describedby="fn-1">1</a></sup>, и без записи.',
    )
    expect(list).toEqual({
      kind: 'footnotes',
      key: 'n',
      anchors: true,
      items: [
        { number: 1, html: 'Пояснение', url: '' },
        { number: 2, html: 'Первая <b>книга</b>', url: 'https://example.test/a' },
      ],
    })
  })

  it('draws the number alone in a feed and inside a link', () => {
    const [first] = viewBlocks(sample, {}, { anchors: false })
    expect((first as { html: string }).html).toBe(
      'Раз<sup class="footnote-ref">1</sup> и два<sup class="footnote-ref">2</sup>',
    )
    expect(
      cleanInlineHtml(`<a href="https://example.test/">x${marker(A)}</a>`, {}, (_, inLink) =>
        inLink ? 'plain' : 'link',
      ),
    ).toBe('<a href="https://example.test/" rel="nofollow ugc noopener noreferrer">xplain</a>')
  })

  it('never draws what a marker holds', () => {
    expect(cleanInlineHtml(`a<sup data-footnote="${A}"><img src=x onerror=alert(1)>[9]</sup>b`)).toBe('ab')
  })

  it('jump to the footnote and back: the list with DPUB-ARIA roles, back links and safe source links', () => {
    const wrapper = mount(PostBlocks, { props: { document: sample } })
    const section = wrapper.get('[data-testid="post-footnotes"]')
    expect(section.attributes('role')).toBe('doc-endnotes')
    expect(section.get('h2').text()).toBe('Источники')
    const items = section.findAll('[data-testid="post-footnote"]')
    expect(items.map((item) => item.attributes('id'))).toEqual(['fn-1', 'fn-2'])
    expect(items[0]!.attributes('role')).toBe('doc-endnote')
    const back = items[1]!.get('[data-testid="post-footnote-back"]')
    expect(back.attributes()).toMatchObject({
      href: '#fnref-2',
      role: 'doc-backlink',
      'aria-label': 'Вернуться к тексту, сноска 2',
    })
    const source = items[1]!.get('[data-testid="post-footnote-source"]')
    expect(source.attributes()).toMatchObject({
      href: 'https://example.test/a',
      rel: 'noopener noreferrer nofollow ugc',
      target: '_blank',
    })
    expect(items[0]!.find('[data-testid="post-footnote-source"]').exists()).toBe(false)
    // Every marker links to a footnote that is on the page, and every back link to a marker that is.
    const ids = new Set(wrapper.findAll('[id]').map((node) => node.attributes('id')))
    for (const link of wrapper.findAll('a[href^="#"]'))
      expect(ids.has(link.attributes('href')!.slice(1))).toBe(true)
  })

  it('has no ids and no back links in a feed', () => {
    const wrapper = mount(PostBlocks, { props: { document: sample, feed: true } })
    expect(wrapper.findAll('[id^="fn"]')).toHaveLength(0)
    expect(wrapper.find('[data-testid="post-footnote-back"]').exists()).toBe(false)
    expect(wrapper.findAll('[data-testid="post-footnote"]')).toHaveLength(2)
  })

  it('draws no list when no marker points to it', () => {
    const wrapper = mount(PostBlocks, {
      props: { document: post([{ id: A, text: 'a', url: '' }], 'без сносок') },
    })
    expect(wrapper.find('[data-testid="post-footnotes"]').exists()).toBe(false)
    expect(wrapper.find('[data-testid="post-block-unknown"]').exists()).toBe(false)
  })
})

describe('schema.org markup of the sources', () => {
  const input = {
    title: 'Про котов',
    url: 'https://site.test/u/anna/post',
    document: sample,
    publishedAt: '2026-11-01T10:00:00Z',
    updatedAt: '2026-11-02T10:00:00Z',
  }

  it('gives the sources with an address as the citation of the Article, in footnote order', () => {
    expect(footnoteSources(sample)).toEqual([{ name: 'Первая книга', url: 'https://example.test/a' }])
    expect(postArticle(input)).toEqual({
      '@context': 'https://schema.org',
      '@type': 'Article',
      headline: 'Про котов',
      url: 'https://site.test/u/anna/post',
      mainEntityOfPage: 'https://site.test/u/anna/post',
      datePublished: '2026-11-01T10:00:00Z',
      dateModified: '2026-11-02T10:00:00Z',
      citation: [{ '@type': 'CreativeWork', name: 'Первая книга', url: 'https://example.test/a' }],
    })
  })

  it('has no citation without sources', () => {
    expect(postArticle({ ...input, document: post([], 'текст') })).not.toHaveProperty('citation')
  })

  it('cannot end its script element or open a comment, and reads back as the same JSON', () => {
    const hostile = post(
      [
        {
          id: A,
          text: '&lt;/script&gt;&lt;script&gt;alert(1)&lt;/script&gt; &lt;!-- x',
          url: 'https://example.test/?a=1&b=</script>',
        },
      ],
      `x${marker(A)}`,
    )
    const text = postJsonLd({ ...input, title: '</script><script>alert(1)</script>', document: hostile })
    expect(text).not.toMatch(/<|>/)
    expect(text).not.toContain('&')
    const read = JSON.parse(text) as { headline: string; citation: { name: string; url: string }[] }
    expect(read.headline).toBe('</script><script>alert(1)</script>')
    expect(read.citation[0]!.name).toBe('</script><script>alert(1)</script> <!-- x')
    expect(read.citation[0]!.url).toBe('https://example.test/?a=1&b=</script>')
  })
})
