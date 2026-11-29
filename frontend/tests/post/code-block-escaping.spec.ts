import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import CodeBlock from '../../components/post/CodeBlock.vue'
import { highlightCode } from '../../utils/highlight'

// E05-15, ADR-0145: the highlighted code goes into the page through v-html, so the author's text must come out
// escaped — markup in a code block is shown, never parsed.
const markup = '<img src=x onerror="alert(1)"><script>alert(2)</script>'

describe('code block escaping', () => {
  it('highlights markup as escaped text in every language', () => {
    for (const language of ['xml', 'javascript'] as const) {
      const html = highlightCode(markup, language) ?? ''

      expect(html).not.toMatch(/<img|<script/i)
      expect(html).toContain('&lt;')
    }
  })

  it('shows the markup as text once highlighted, with no element made from it', async () => {
    vi.stubGlobal('IntersectionObserver', undefined)
    const wrapper = mount(CodeBlock, { props: { code: markup, language: 'xml' } })

    await vi.waitFor(() => expect(wrapper.attributes('data-highlight')).toBe('done'))
    const code = wrapper.get('[data-testid="code-text"]')
    expect(code.text()).toBe(markup)
    expect(code.find('img').exists()).toBe(false)
    expect(code.find('script').exists()).toBe(false)
    vi.unstubAllGlobals()
  })
})
