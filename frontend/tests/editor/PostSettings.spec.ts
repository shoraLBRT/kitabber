import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import PostSettings from '../../components/editor/PostSettings.vue'
import type { CommentPolicy } from '../../api/posts'
import type { ImageUpload } from '../../editor/image'

// The settings of publishing in the editor (E05-24, docs/ui/editor.md, ADR-0150): the own cover, uploaded like the
// «Фото» block and taken off with «Убрать обложку», and who may comment. The server checks both again
// (PostSettingsApiTests); the page against the fake API is in e2e/post-settings.spec.ts.
let wrapper: ReturnType<typeof mountSettings>

function mountSettings(options: { upload?: (file: File) => Promise<ImageUpload> } = {}) {
  document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
  const view = mount(PostSettings, {
    props: {
      cover: null as string | null,
      comments: 'everyone' as CommentPolicy,
      upload: options.upload,
      'onUpdate:cover': (value: string | null) => view.setProps({ cover: value }),
      'onUpdate:comments': (value: CommentPolicy) => view.setProps({ comments: value }),
    },
    attachTo: '#app',
  })
  return view
}

afterEach(() => {
  wrapper?.unmount()
  vi.restoreAllMocks()
})

async function pick(file = new File(['x'], 'cover.png', { type: 'image/png' })) {
  const input = wrapper.get<HTMLInputElement>('[data-testid="editor-cover-input"]')
  Object.defineProperty(input.element, 'files', { value: [file], configurable: true })
  await input.trigger('change')
  await flushPromises()
}

describe('PostSettings', () => {
  it('uploads the picked picture as the cover, shows it and takes it off', async () => {
    vi.spyOn(URL, 'createObjectURL').mockReturnValue('blob:cover')
    vi.spyOn(URL, 'revokeObjectURL').mockImplementation(() => {})
    const upload = vi.fn(async (): Promise<ImageUpload> => ({ status: 'uploaded', media: 'm1' }))
    wrapper = mountSettings({ upload })
    expect(wrapper.get('[data-testid="editor-cover-add"]').text()).toBe('Добавить обложку')

    await pick()

    expect(upload).toHaveBeenCalledOnce()
    expect(wrapper.emitted('update:cover')).toEqual([['m1']])
    expect(wrapper.get('[data-testid="editor-cover-picture"]').attributes('src')).toBe('blob:cover')
    expect(wrapper.get('[data-testid="editor-cover-add"]').text()).toBe('Заменить обложку')

    await wrapper.get('[data-testid="editor-cover-remove"]').trigger('click')
    expect(wrapper.emitted('update:cover')).toEqual([['m1'], [null]])
    expect(wrapper.find('[data-testid="editor-cover"]').exists()).toBe(false)
  })

  it('says when the picture is not taken and keeps no cover', async () => {
    wrapper = mountSettings({ upload: async () => ({ status: 'unsupported' }) })

    await pick()

    expect(wrapper.get('[data-testid="editor-cover-error"]').text()).toContain('Не удалось загрузить обложку')
    expect(wrapper.emitted('update:cover')).toBeUndefined()
  })

  it('chooses who may comment: everyone, the subscribers or no one', async () => {
    wrapper = mountSettings()
    const menu = () => wrapper.get('[data-testid="editor-comments"] button')
    expect(menu().attributes('aria-label')).toBe('Комментарии: все. Кто может комментировать')

    await menu().trigger('click')
    await flushPromises()
    const items = [...document.querySelectorAll('[role="menuitem"]')].map((item) => item.textContent?.trim())
    expect(items).toEqual(['все', 'подписчики', 'никто'])
    ;(document.querySelector('[role="menuitem"][data-id="nobody"]') as HTMLElement).click()
    await flushPromises()

    expect(wrapper.emitted('update:comments')).toEqual([['nobody']])
    expect(menu().attributes('aria-label')).toBe('Комментарии: никто. Кто может комментировать')
  })

  it('closes the post to search engines and opens it again', async () => {
    wrapper = mountSettings()
    const box = wrapper.get<HTMLInputElement>('[data-testid="editor-no-index"]')
    expect(box.element.checked).toBe(false)
    expect(box.element.labels?.[0]?.textContent?.trim()).toBe('Скрыть от поисковиков')

    await box.setValue(true)
    await box.setValue(false)

    expect(wrapper.emitted('update:noIndex')).toEqual([[true], [false]])
  })

  it('shows a cover kept on the server from its sources, and no button without an upload', () => {
    wrapper = mount(PostSettings, {
      props: {
        cover: 'm2',
        comments: 'subscribers',
        sources: [{ url: 'https://img.test/c-640.webp', width: 640 }],
      },
    })
    expect(wrapper.get('[data-testid="editor-cover"] img').attributes('srcset')).toContain('c-640.webp 640w')
    expect(wrapper.find('[data-testid="editor-cover-add"]').exists()).toBe(false)
  })
})
