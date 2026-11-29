import { DOMWrapper, flushPromises, mount, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import PostPreview from '../../components/editor/PostPreview.vue'

// The preview window of the editor (E05-23, ADR-0149): it frames the preview page of the saved draft, «Компьютер /
// Телефон» is a group of radio buttons that changes the frame's width, and a new revision loads the frame anew. That
// the page inside is drawn by the post page's components and lays out like a phone at 390 px is in e2e/preview.spec.ts.

const draftId = '0195f3a0-0000-7000-8000-0000000000d1'
const page = () => new DOMWrapper(document.body)
let wrapper: VueWrapper | undefined

function mountPreview(revision: number | null = 2) {
  wrapper = mount(PostPreview, { props: { draftId, revision, open: true }, attachTo: '#app' })
  return wrapper
}

beforeEach(() => {
  document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
})

afterEach(() => {
  wrapper?.unmount()
})

describe('PostPreview', () => {
  it('frames the preview page of the draft at the revision it shows, and says it is loading until it loads', async () => {
    mountPreview()
    await flushPromises()
    const frame = page().get('iframe[data-testid="preview-frame"]')
    expect(frame.attributes('src')).toBe(`/write/preview/${draftId}?v=2`)
    expect(frame.attributes('title')).toBe('Пост так, как его увидят читатели')
    expect(page().get('[role="status"]').text()).toBe('Загружаем предпросмотр…')

    await frame.trigger('load')
    expect(page().find('[role="status"]').exists()).toBe(false)
  })

  it('switches between the views of a computer and of a phone with radio buttons, the computer first', async () => {
    mountPreview()
    await flushPromises()
    const preview = page().get('[data-testid="post-preview"]')
    const desktop = page().get<HTMLInputElement>('[data-testid="preview-view-desktop"]')
    const phone = page().get<HTMLInputElement>('[data-testid="preview-view-phone"]')
    expect(page().get('fieldset legend').text()).toBe('Вид')
    expect([desktop.attributes('type'), phone.attributes('type')]).toEqual(['radio', 'radio'])
    expect(desktop.attributes('name')).toBe(phone.attributes('name'))
    expect(desktop.element.parentElement?.textContent?.trim()).toBe('Компьютер')
    expect(phone.element.parentElement?.textContent?.trim()).toBe('Телефон')
    expect(desktop.element.checked).toBe(true)
    expect(preview.attributes('data-view')).toBe('desktop')
    // The chosen view takes the focus first, so the arrows move between the two at once.
    expect(document.activeElement).toBe(desktop.element)

    await phone.setValue(true)
    expect(preview.attributes('data-view')).toBe('phone')
    await desktop.setValue(true)
    expect(preview.attributes('data-view')).toBe('desktop')
  })

  it('loads the frame anew for a new revision', async () => {
    const preview = mountPreview(2)
    await flushPromises()
    const first = page().get('iframe').element
    await preview.setProps({ revision: 3 })
    const next = page().get('iframe')
    expect(next.attributes('src')).toBe(`/write/preview/${draftId}?v=3`)
    expect(next.element).not.toBe(first)
  })
})
