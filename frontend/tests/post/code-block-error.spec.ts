import { mount } from '@vue/test-utils'
import { describe, expect, it, vi } from 'vitest'
import CodeBlock from '../../components/post/CodeBlock.vue'

// E05-15, ADR-0145: when the highlighter cannot be loaded (a network failure on the lazy chunk), the code stays the
// plain text the page drew first.
vi.mock('../../utils/highlight', () => {
  throw new Error('chunk failed to load')
})

describe('CodeBlock without its highlighter', () => {
  it('keeps the plain text and marks the error', async () => {
    vi.stubGlobal('IntersectionObserver', undefined)
    const wrapper = mount(CodeBlock, { props: { code: 'const a = 1', language: 'javascript' } })

    await vi.waitFor(() => expect(wrapper.attributes('data-highlight')).toBe('error'))
    expect(wrapper.get('[data-testid="code-text"]').text()).toBe('const a = 1')
    expect(wrapper.find('.hljs-keyword').exists()).toBe(false)
    vi.unstubAllGlobals()
  })
})
