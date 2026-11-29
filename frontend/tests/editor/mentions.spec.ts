import { describe, expect, it } from 'vitest'
import { actionText } from '../../api/notifications'
import { cleanInline, cleanPastedHtml } from '../../editor/inline'
import { triggerIn, withMentionLabels } from '../../editor/mentions'
import type { PostDocument } from '../../editor/document'
import { cleanInlineHtml, type Mentions } from '../../utils/inline-html'
import { viewBlocks } from '../../utils/post-blocks'

// E05-21, ADR-0148: a mention holds the blog's id alone; the reader's page and the editor show the blog as it is now.
const anna = '0198c0de-1111-7222-8333-944455556666'
const gone = '0198c0de-2222-7222-8333-944455556666'
const mentions: Mentions = { [anna]: { id: anna, name: 'Анна <Петрова>', nickname: 'anna' } }

describe('cleanInlineHtml with mentions', () => {
  it('draws a mention from the id: the current name and a link to the blog, never the stored text', () => {
    expect(cleanInlineHtml(`Привет, <a data-mention="${anna}">@Самозванец</a>!`, mentions)).toBe(
      `Привет, <a href="/u/anna" class="mention" data-mention="${anna}">@Анна &lt;Петрова&gt;</a>!`,
    )
  })

  it('draws a blog that is gone as «удалённый аккаунт», not a link', () => {
    expect(cleanInlineHtml(`<b><a data-mention="${gone}"></a></b>`, mentions)).toBe(
      '<b><span class="mention mention--gone">удалённый аккаунт</span></b>',
    )
  })

  it('leads to the blog by its id while it has no nickname, and names it by the nickname without a name', () => {
    const plain: Mentions = { [anna]: { id: anna, name: null, nickname: null } }
    expect(cleanInlineHtml(`<a data-mention="${anna}"></a>`, plain)).toBe(
      `<a href="/u/${anna}" class="mention" data-mention="${anna}">@Без имени</a>`,
    )
    expect(
      cleanInlineHtml(`<a data-mention="${anna}"></a>`, { [anna]: { id: anna, name: ' ', nickname: 'ann' } }),
    ).toContain('>@ann</a>')
  })

  it('keeps a link whose data-mention is not an id an ordinary link', () => {
    expect(cleanInlineHtml('<a data-mention="x" href="https://a.test">a</a>')).toBe(
      '<a href="https://a.test" rel="nofollow ugc noopener noreferrer">a</a>',
    )
  })

  it('gives the mentions to every text block of a post', () => {
    const blocks = viewBlocks(
      {
        blocks: [
          { id: 'p', type: 'paragraph', data: { text: `<a data-mention="${anna}"></a>` } },
          { id: 'l', type: 'list', data: { style: 'unordered', items: [`<a data-mention="${anna}"></a>`] } },
        ],
      },
      mentions,
    )
    expect(JSON.stringify(blocks)).not.toContain('Самозванец')
    expect(blocks.map((b) => JSON.stringify(b).includes('@Анна'))).toEqual([true, true])
  })
})

describe('triggerIn', () => {
  it('asks for blogs after @ and for tags after # at the start of a word', () => {
    expect(triggerIn('Привет, @ан', 11)).toEqual({ kind: 'blog', query: 'ан', start: 8 })
    expect(triggerIn('#кин', 4)).toEqual({ kind: 'tag', query: 'кин', start: 0 })
    expect(triggerIn('(@a', 3)).toEqual({ kind: 'blog', query: 'a', start: 1 })
  })

  it('asks for nothing inside a word, without a letter after the sign, or past the caret', () => {
    expect(triggerIn('mail@host', 9)).toBeNull()
    expect(triggerIn('page#part', 9)).toBeNull()
    expect(triggerIn('Привет @', 8)).toBeNull()
    expect(triggerIn('@ан и', 5)).toBeNull()
  })
})

describe('mentions in the editor', () => {
  it('writes the current names into a draft that comes back, in its text fields only', () => {
    const document = {
      version: 1,
      blocks: [
        {
          id: 'p',
          type: 'paragraph',
          data: { text: `<a data-mention="${anna}"></a> и <a data-mention="${gone}"></a>` },
        },
        { id: 'c', type: 'code', data: { code: `<a data-mention="${anna}"></a>`, language: 'plain' } },
      ],
    } as unknown as PostDocument
    const shown = withMentionLabels(document, mentions)
    expect((shown.blocks[0]!.data as { text: string }).text).toBe(
      `<a data-mention="${anna}">@Анна &lt;Петрова&gt;</a> и <a data-mention="${gone}">удалённый аккаунт</a>`,
    )
    expect(shown.blocks[1]).toEqual(document.blocks[1])
  })

  it('keeps a mention through the cleaning of the editor and of pasted HTML, apart from a link next to it', () => {
    const html = `<b><a data-mention="${anna}" href="https://evil.test" class="x">@Анна</a></b><a data-mention="${gone}">@Б</a>`
    expect(cleanInline(html)).toBe(
      `<b><a data-mention="${anna}">@Анна</a></b><a data-mention="${gone}">@Б</a>`,
    )
    expect(
      cleanPastedHtml(`<p>Привет, <a href="/u/anna" class="mention" data-mention="${anna}">@Анна</a></p>`),
    ).toBe(`<p>Привет, <a data-mention="${anna}">@Анна</a></p>`)
  })

  it('names the notification of a mention in a post', () => {
    expect(actionText({ type: 'post_mention' })).toBe('упомянул вас в посте')
  })
})
