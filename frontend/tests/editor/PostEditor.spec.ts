import type { OutputData } from '@editorjs/editorjs'
import { DOMWrapper, flushPromises, mount } from '@vue/test-utils'
import { reactive } from 'vue'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import type { CommentPolicy } from '../../api/posts'
import PostEditor from '../../components/editor/PostEditor.vue'
import type { PublishInput, PublishOutcome } from '../../api/publish'
import type { Draft, DraftSaveInput, DraftSaveOutcome } from '../../api/drafts'
import type { EditablePost, PostEditInput, PostEditOutcome } from '../../api/post-edit'
import type { CreateEngine, EngineOptions } from '../../editor/engine'
import { postTitleMaxLength } from '../../editor/publish'
import type { QuickPostHandoff } from '../../editor/quick-post'
import type { TopicRulesLookup } from '../../api/topic-management'
import { useToast } from '../../composables/useToast'

// Publishing from the editor (E05-09, docs/ui/editor.md, ADR-0046): «Опубликовать» waits for text, the title is
// optional and its length is checked before anything is sent, the topic goes as the blog, the server's field errors
// are shown in place and any other refusal is a toast with the window still open. Editor.js is a fake (docs/TESTING.md).
class FakeEngine {
  data: OutputData
  constructor(readonly options: EngineOptions) {
    this.data = structuredClone(options.data)
  }
  type(...texts: string[]) {
    this.data = { blocks: texts.map((text, i) => ({ id: `b${i}`, type: 'paragraph', data: { text } })) }
    this.options.onChange()
  }
  save = async () => structuredClone(this.data)
  render = async (next: OutputData) => {
    this.data = structuredClone(next)
  }
  caret = () => null
  setCaret = () => undefined
  menus = 0
  formats: string[] = []
  openBlockMenu = () => {
    this.menus++
  }
  format = (mark: string) => {
    this.formats.push(mark)
  }
  images: File[] = []
  addImage = (file: File) => {
    this.images.push(file)
  }
  destroy = () => undefined
}

const topics = [
  { id: '0195f3a0-0000-7000-8000-0000000000t1', name: 'Игры', nickname: 'games' },
  { id: '0195f3a0-0000-7000-8000-0000000000t2', name: 'Книги', nickname: 'books' },
]

let engine: FakeEngine
let wrapper: ReturnType<typeof mount<typeof PostEditor>>

const createEngine: CreateEngine = async (options) => {
  engine = new FakeEngine(options)
  return engine
}

// The window teleports to #teleports, as on the site; the stub of Teleport re-renders the window without end.
async function mountEditor(
  publish: (input: PublishInput) => Promise<PublishOutcome>,
  initial: QuickPostHandoff | null = null,
  defaultComments: CommentPolicy | null = null,
) {
  document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
  wrapper = mount(PostEditor, {
    props: { topics, publish, createEngine, initial, defaultComments },
    attachTo: '#app',
  })
  await flushPromises()
}

const page = () => new DOMWrapper(document.body)
const button = () => page().get('[data-testid="editor-publish"]')

async function type(...texts: string[]) {
  engine.type(...texts)
  await flushPromises()
}

async function clickPublish() {
  await button().trigger('click')
  await flushPromises()
}

const published = (path = '/u/anna/0195f3a0-0000-7000-8000-0000000000c9'): PublishOutcome => ({
  status: 'published',
  path,
  post: {} as never,
})

afterEach(() => {
  wrapper?.unmount()
  useToast().clear()
})

describe('PostEditor', () => {
  it('gives a phone the panel above the keyboard, wired to the blocks (E05-10)', async () => {
    vi.spyOn(window, 'matchMedia').mockImplementation(
      (query) =>
        ({
          matches: true,
          media: query,
          addEventListener: () => {},
          removeEventListener: () => {},
        }) as unknown as MediaQueryList,
    )
    await mountEditor(vi.fn(async () => published()))

    const bar = page().get('[data-testid="editor-keyboard-bar"]')
    // The bar is the row between the text and «Опубликовать», the row the window keeps above the keyboard.
    expect(bar.element.nextElementSibling?.tagName).toBe('FOOTER')
    await page().get('[data-testid="keyboard-bar-add"]').trigger('click')
    await page().get('[data-testid="keyboard-bar-bold"]').trigger('click')
    await page().get('[data-testid="keyboard-bar-italic"]').trigger('click')
    expect(engine.menus).toBe(1)
    expect(engine.formats).toEqual(['bold', 'italic'])
    vi.restoreAllMocks()
  })

  it('starts from what the quick post handed over: its blocks and its topic (E05-29)', async () => {
    const blocks = [
      { id: 'q1', type: 'paragraph' as const, data: { text: 'Из быстрой формы' } },
      { id: 'q2', type: 'image' as const, data: { media: 'm1', width: 40, height: 30, caption: '' } },
    ]
    const publish = vi.fn(async (_: PublishInput) => published())
    // The hand-off comes from the page's reactive state (useState), as on the site.
    await mountEditor(publish, reactive({ document: { version: 1, blocks }, topicId: topics[1]!.id }))

    expect(engine.options.data.blocks).toEqual(blocks)
    expect(page().get('[data-testid="editor-topic"]').text()).toContain('Книги')
    expect(button().attributes('disabled')).toBeUndefined()
    await clickPublish()
    expect(publish.mock.calls[0]![0]).toMatchObject({ blogId: topics[1]!.id, body: { version: 1, blocks } })
  })

  it('cannot publish an empty post: the button waits for a block with text', async () => {
    const publish = vi.fn(async () => published())
    await mountEditor(publish)

    expect(button().attributes('disabled')).toBeDefined()
    await type('   ', '<b> </b>')
    expect(button().attributes('disabled')).toBeDefined()

    await type('Первый абзац')
    expect(button().attributes('disabled')).toBeUndefined()
  })

  it('publishes a short post without a title and without a topic, then hands over its address', async () => {
    const publish = vi.fn(async () => published())
    await mountEditor(publish)

    await type('Короткий пост')
    await clickPublish()

    expect(publish).toHaveBeenCalledWith({
      draftId: null,
      revision: null,
      title: null,
      blogId: null,
      body: { version: 1, blocks: [{ id: 'b0', type: 'paragraph', data: { text: 'Короткий пост' } }] },
      cover: null,
      comments: 'everyone',
      noIndex: false,
    })
    expect(wrapper.emitted('published')).toEqual([['/u/anna/0195f3a0-0000-7000-8000-0000000000c9']])
  })

  it('starts a new post with the blog’s default of who may comment (E09-14)', async () => {
    const publish = vi.fn(async () => published())
    await mountEditor(publish, null, 'subscribers')

    expect(page().get('[data-testid="editor-comments"] button').attributes('aria-label')).toBe(
      'Комментарии: подписчики. Кто может комментировать',
    )
    await type('Пост для подписчиков')
    await clickPublish()

    expect(publish).toHaveBeenCalledWith(expect.objectContaining({ comments: 'subscribers' }))
  })

  it('sends the trimmed title and the chosen topic', async () => {
    const publish = vi.fn(async () => published())
    await mountEditor(publish)
    expect(page().get('[data-testid="editor-topic"] button').attributes('aria-label')).toBe('Тема: Без темы')

    await page().get('[data-testid="editor-topic"] button').trigger('click')
    await page().get('[role="menuitem"][data-id="0195f3a0-0000-7000-8000-0000000000t2"]').trigger('click')
    await page().get('[data-testid="editor-title"]').setValue('  Книги осени  ')
    await type('Что почитать')
    await clickPublish()

    expect(page().get('[data-testid="editor-topic"] button').attributes('aria-label')).toBe('Тема: Книги')
    expect(publish).toHaveBeenCalledWith(
      expect.objectContaining({ title: 'Книги осени', blogId: '0195f3a0-0000-7000-8000-0000000000t2' }),
    )
  })

  it('checks the length of the title before sending and shows the error under it', async () => {
    const publish = vi.fn(async () => published())
    await mountEditor(publish)

    await page()
      .get('[data-testid="editor-title"]')
      .setValue('я'.repeat(postTitleMaxLength + 1))
    await type('Текст')
    await clickPublish()

    expect(publish).not.toHaveBeenCalled()
    expect(page().get('[data-testid="editor-title-error"]').text()).toBe('Заголовок длиннее 120 символов.')
    expect(page().get('[data-testid="editor-title"]').attributes('aria-invalid')).toBe('true')
    expect(document.activeElement).toBe(page().get('[data-testid="editor-title"]').element)
  })

  it('shows the loading state while publishing and sends once', async () => {
    let finish!: (outcome: PublishOutcome) => void
    const publish = vi.fn(() => new Promise<PublishOutcome>((done) => (finish = done)))
    await mountEditor(publish)

    await type('Текст')
    await clickPublish()
    await clickPublish()

    expect(button().attributes('aria-busy')).toBe('true')
    expect(publish).toHaveBeenCalledTimes(1)
    finish(published())
    await flushPromises()
    expect(button().attributes('aria-busy')).toBeUndefined()
  })

  it('shows the server field errors in place', async () => {
    const publish = vi.fn(async (): Promise<PublishOutcome> => ({
      status: 'invalid',
      errors: { 'body.blocks[0]': 'Блок больше 64 КБ.' },
      draftId: 'draft-1',
    }))
    await mountEditor(publish)

    await type('Текст')
    await clickPublish()

    const error = page().get('[data-testid="editor-body-error"]')
    expect(error.text()).toBe('Блок больше 64 КБ.')
    expect(document.activeElement).toBe(error.element)
    expect(wrapper.emitted('published')).toBeUndefined()
  })

  it('tells why the server refused in a toast, keeps the window and retries the same draft', async () => {
    const publish = vi
      .fn<(input: PublishInput) => Promise<PublishOutcome>>()
      .mockResolvedValueOnce({ status: 'email-not-confirmed', draftId: 'draft-1' })
      .mockResolvedValueOnce({ status: 'error', draftId: 'draft-1' })
      .mockResolvedValueOnce(published())
    await mountEditor(publish)
    const toasts = useToast().toasts

    await type('Текст')
    await clickPublish()
    expect(toasts.at(-1)).toMatchObject({
      tone: 'error',
      message: 'Чтобы публиковать, подтвердите почту в настройках аккаунта.',
    })

    await clickPublish()
    expect(toasts.at(-1)?.message).toBe('Не удалось опубликовать пост. Попробуйте ещё раз.')
    expect(wrapper.emitted('close')).toBeUndefined()

    await clickPublish()
    expect(publish.mock.calls.map(([input]) => input.draftId)).toEqual([null, 'draft-1', 'draft-1'])
    expect(wrapper.emitted('published')).toHaveLength(1)
  })

  it('asks a guest to sign in', async () => {
    await mountEditor(async () => ({ status: 'unauthorized' }))

    await type('Текст')
    await clickPublish()

    expect(wrapper.emitted('unauthorized')).toHaveLength(1)
  })

  it('shows «Горячие клавиши» from «?» and on Ctrl+/ with the keys of the platform (E05-25)', async () => {
    await mountEditor(vi.fn(async () => published()))
    expect(page().find('[data-testid="editor-shortcuts"]').exists()).toBe(false)

    await page().get('[data-testid="editor-shortcuts-open"]').trigger('click')
    await flushPromises()
    const help = page().get('[data-testid="editor-shortcuts"]')
    expect(help.attributes('data-platform')).toBe('other')
    expect(help.text()).toContain('##')
    expect(help.get('[data-testid="shortcuts-blocks"]').text()).toContain('Заголовок')
    const combos = help.findAll('[data-testid="shortcut-words"]').map((combo) => combo.text())
    expect(combos).toContain('Ctrl+Alt+2')
    expect(combos).toContain('Ctrl+Shift+8')
    expect(combos).toContain('Ctrl+/')

    await page().get('.ui-dialog__close').trigger('click')
    await flushPromises()
    expect(page().find('[data-testid="editor-shortcuts"]').exists()).toBe(false)

    const platform = vi.spyOn(navigator, 'platform', 'get').mockReturnValue('MacIntel')
    try {
      page()
        .get('[data-testid="editor-title"]')
        .element.dispatchEvent(
          new KeyboardEvent('keydown', { code: 'Slash', key: '/', metaKey: true, bubbles: true }),
        )
      await flushPromises()
      const mac = page().get('[data-testid="editor-shortcuts"]')
      expect(mac.attributes('data-platform')).toBe('mac')
      const labels = mac.findAll('[data-testid="shortcut-words"]').map((combo) => combo.text())
      expect(labels).toContain('Cmd+Option+2')
      expect(mac.text()).toContain('⌘')
    } finally {
      platform.mockRestore()
    }
  })

  it('publishes on Ctrl+Enter', async () => {
    const publish = vi.fn(async () => published())
    await mountEditor(publish)

    await type('Текст')
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', ctrlKey: true, bubbles: true }))
    await flushPromises()

    expect(publish).toHaveBeenCalledTimes(1)
  })
})

// Drafts with autosave (E05-22, ADR-0131): the editor keeps the text as a draft, says where it is, reopens a saved
// draft with the text not yet saved over it, and never overwrites a draft another tab changed.
describe('PostEditor with autosave', () => {
  const draftId = '0195f3a0-0000-7000-8000-0000000000d1'
  const otherId = '0195f3a0-0000-7000-8000-0000000000d2'
  const blogId = '0195f3a0-0000-7000-8000-0000000000b1'
  const paragraph = (text: string) => ({
    version: 1,
    blocks: [{ id: 'b0', type: 'paragraph' as const, data: { text } }],
  })
  const saved = (id = draftId, revision = 1): DraftSaveOutcome => ({
    status: 'saved',
    draftId: id,
    revision,
    blogId,
  })

  async function mountWithDrafts(
    saveDraft: (input: DraftSaveInput) => Promise<DraftSaveOutcome>,
    opened: (Omit<Draft, 'cover' | 'comments' | 'noIndex'> & Partial<Draft>) | null = null,
    publish = vi.fn(async (_: PublishInput) => published()),
  ) {
    document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
    const draft: Draft | null = opened
      ? { cover: null, comments: 'everyone', noIndex: false, ...opened }
      : null
    wrapper = mount(PostEditor, {
      props: { topics, publish, createEngine, saveDraft, draft, draftKey: draft?.id ?? null },
      attachTo: '#app',
    })
    await flushPromises()
    return publish
  }

  const saveState = () => page().get('[data-testid="editor-save-state"]')

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] })
    localStorage.clear()
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  it('saves the text a moment after the writing pauses and says so', async () => {
    const saveDraft = vi.fn(async (_: DraftSaveInput) => saved())
    await mountWithDrafts(saveDraft)
    expect(saveState().text()).toBe('')

    await type('Черновик пишется')
    expect(saveDraft).not.toHaveBeenCalled()
    await vi.advanceTimersByTimeAsync(1500)
    await flushPromises()

    expect(saveDraft).toHaveBeenCalledTimes(1)
    expect(saveDraft.mock.calls[0]![0]).toMatchObject({
      draftId: null,
      body: paragraph('Черновик пишется'),
    })
    expect(saveState().text()).toBe('Черновик сохранён')
    expect(wrapper.emitted('draft')).toEqual([[draftId]])
  })

  it('opens a saved draft and brings back the text the browser kept over it', async () => {
    localStorage.setItem(
      `posts.draft.${draftId}:closed-tab`,
      JSON.stringify({
        draftId,
        revision: 2,
        title: 'Из браузера',
        topicId: blogId,
        body: paragraph('Не успело'),
      }),
    )
    const saveDraft = vi.fn(async (_: DraftSaveInput) => saved(draftId, 3))
    await mountWithDrafts(saveDraft, {
      id: draftId,
      revision: 2,
      title: 'С сервера',
      blogId,
      body: paragraph('Старое'),
    })

    expect(engine.options.data.blocks[0]!.data).toEqual({ text: 'Не успело' })
    const title = page().get('[data-testid="editor-title"]').element as HTMLTextAreaElement
    expect(title.value).toBe('Из браузера')
    await vi.advanceTimersByTimeAsync(1500)
    await flushPromises()

    expect(saveDraft.mock.calls[0]![0]).toMatchObject({
      draftId,
      revision: 2,
      body: paragraph('Не успело'),
    })
  })

  it('brings back one tab’s text and keeps the text another tab left as a separate draft', async () => {
    const left = (tab: string, text: string, revision: number, savedAt: number) =>
      localStorage.setItem(
        `posts.draft.${draftId}:${tab}`,
        JSON.stringify({ draftId, revision, title: '', topicId: blogId, body: paragraph(text), savedAt }),
      )
    left('first', 'Из первой вкладки', 2, 1000)
    left('second', 'Из второй вкладки', 1, 2000)
    const saveDraft = vi.fn(async (input: DraftSaveInput) =>
      input.draftId ? saved(draftId, 3) : saved(otherId, 1),
    )
    await mountWithDrafts(saveDraft, {
      id: draftId,
      revision: 2,
      title: null,
      blogId,
      body: paragraph('С сервера'),
    })
    await flushPromises()

    expect(engine.options.data.blocks[0]!.data).toEqual({ text: 'Из первой вкладки' })
    expect(saveDraft.mock.calls[0]![0]).toMatchObject({
      draftId: null,
      revision: null,
      body: paragraph('Из второй вкладки'),
    })
    await vi.advanceTimersByTimeAsync(1500)
    await flushPromises()

    expect(saveDraft.mock.calls[1]![0]).toMatchObject({
      draftId,
      revision: 2,
      body: paragraph('Из первой вкладки'),
    })
    expect(Object.keys(localStorage).filter((key) => key.startsWith('posts.draft'))).toEqual([])
  })

  it('opens a saved draft as it is and saves nothing until it changes', async () => {
    const saveDraft = vi.fn(async (_: DraftSaveInput) => saved())
    await mountWithDrafts(saveDraft, {
      id: draftId,
      revision: 5,
      title: 'С сервера',
      blogId,
      body: paragraph('Текст'),
    })

    expect(engine.options.data.blocks[0]!.data).toEqual({ text: 'Текст' })
    await vi.advanceTimersByTimeAsync(5000)
    expect(saveDraft).not.toHaveBeenCalled()
  })

  it('keeps the text as a separate draft when another tab changed the draft, and says so', async () => {
    const answers: DraftSaveOutcome[] = [{ status: 'conflict' }, saved(otherId, 1)]
    const saveDraft = vi.fn(async (_: DraftSaveInput) => answers.shift()!)
    await mountWithDrafts(saveDraft, {
      id: draftId,
      revision: 1,
      title: null,
      blogId,
      body: paragraph('Общий'),
    })

    await type('Моя версия')
    await vi.advanceTimersByTimeAsync(1500)
    await flushPromises()

    const notice = page().get('[data-testid="editor-draft-forked"]')
    expect(notice.text()).toContain('Ваша версия сохранена отдельным черновиком')
    expect(page().get('[data-testid="editor-draft-other"]').attributes('href')).toBe(
      `/write?draft=${draftId}`,
    )
    expect(wrapper.emitted('draft')).toEqual([[otherId]])
  })

  it('publishes the saved draft naming its revision, then keeps nothing in the browser', async () => {
    const saveDraft = vi.fn(async (_: DraftSaveInput) => saved(draftId, 1))
    const publish = await mountWithDrafts(saveDraft)

    await type('Готово к публикации')
    await clickPublish()
    await flushPromises()

    expect(saveDraft).toHaveBeenCalledTimes(1)
    expect(publish.mock.calls[0]![0]).toMatchObject({ draftId, revision: 1 })
    expect(Object.keys(localStorage).filter((key) => key.startsWith('posts.draft'))).toEqual([])
  })

  // E05-23 (ADR-0149): «Предпросмотр» saves the last change first and frames the preview page of the saved draft.
  describe('preview', () => {
    const previewButton = () => page().get('[data-testid="editor-preview"]')
    const frame = () => page().find('[data-testid="preview-frame"]')

    it('waits for text, saves the text at once and frames the saved draft', async () => {
      const saveDraft = vi.fn(async (_: DraftSaveInput) => saved(draftId, 3))
      await mountWithDrafts(saveDraft)
      expect(previewButton().attributes('disabled')).toBeDefined()

      await type('Посмотрю, как выйдет')
      await previewButton().trigger('click')
      await flushPromises()

      // No pause in the writing is waited for: the preview needs what the server keeps now.
      expect(saveDraft).toHaveBeenCalledTimes(1)
      expect(frame().attributes('src')).toBe(`/write/preview/${draftId}?v=3`)
      expect(page().get('.ui-dialog__title').text()).toBe('Предпросмотр поста')
    })

    it('asks a guest to sign in instead', async () => {
      await mountWithDrafts(
        vi.fn(async (_: DraftSaveInput): Promise<DraftSaveOutcome> => ({ status: 'unauthorized' })),
      )
      await type('Пишу без входа')
      await previewButton().trigger('click')
      await flushPromises()

      expect(wrapper.emitted('unauthorized')).toHaveLength(1)
      expect(frame().exists()).toBe(false)
    })

    it('says so in a toast when the draft could not be saved', async () => {
      await mountWithDrafts(
        vi.fn(async (_: DraftSaveInput): Promise<DraftSaveOutcome> => ({ status: 'error' })),
      )
      await type('Нет связи')
      await previewButton().trigger('click')
      await flushPromises()

      expect(useToast().toasts.at(-1)?.message).toBe(
        'Не удалось сохранить черновик для предпросмотра. Попробуйте ещё раз.',
      )
      expect(frame().exists()).toBe(false)
    })

    it('closes the preview on Escape and keeps the editor open', async () => {
      await mountWithDrafts(vi.fn(async (_: DraftSaveInput) => saved()))
      await type('Текст')
      await previewButton().trigger('click')
      await flushPromises()

      page()
        .get('[data-testid="preview-view-desktop"]')
        .element.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }))
      await flushPromises()

      expect(frame().exists()).toBe(false)
      expect(wrapper.emitted('close')).toBeUndefined()
    })
  })
})

// Editing a published post (E07-16, ADR-0157): typing sends nothing, the browser keeps the edit, «Сохранить» sends one
// edit naming the revision, a conflict keeps the text and offers to copy it or open the current version.
describe('PostEditor editing a published post', () => {
  const postId = '0195f3a0-0000-7000-8000-0000000000e1'
  const blogId = '0195f3a0-0000-7000-8000-0000000000b1'
  const path = `/u/anna/${postId}`
  const post: EditablePost = {
    id: postId,
    revision: 3,
    title: 'Коты',
    blogId,
    body: { version: 1, blocks: [{ id: 'b0', type: 'paragraph', data: { text: 'Коты спят.' } }] },
    cover: null,
    comments: 'everyone',
    noIndex: true,
    path,
  }

  async function mountEditing(
    saveEdit: (input: PostEditInput) => Promise<PostEditOutcome>,
    edited: EditablePost = post,
  ) {
    document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
    const publish = vi.fn(async (_: PublishInput) => published())
    wrapper = mount(PostEditor, {
      props: { topics, publish, createEngine, edit: edited, saveEdit },
      attachTo: '#app',
    })
    await flushPromises()
    return publish
  }

  const saveState = () => page().get('[data-testid="editor-save-state"]')
  const unsaved = () => (wrapper.vm as unknown as { unsaved: boolean }).unsaved

  // E07-13, ADR-0232: the settings of the post stay the author's.
  it('shows the settings to the author and not to the co-author', async () => {
    const settings = () => page().find('[data-testid="editor-settings"]').exists()
    await mountEditing(vi.fn())
    expect(settings()).toBe(true)
    wrapper.unmount()
    await mountEditing(vi.fn(), { ...post, coAuthored: true })
    expect(settings()).toBe(false)
  })
  const editKeys = () => Object.keys(localStorage).filter((key) => key.startsWith(`posts.edit.${postId}:`))

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] })
    localStorage.clear()
  })

  afterEach(() => {
    vi.useRealTimers()
    vi.unstubAllGlobals()
  })

  it('opens the post with «Сохранить», without a topic menu or a preview', async () => {
    await mountEditing(vi.fn())
    expect(engine.options.data.blocks[0]?.data).toEqual({ text: 'Коты спят.' })
    expect((page().get('[data-testid="editor-title"]').element as HTMLTextAreaElement).value).toBe('Коты')
    expect(button().text()).toBe('Сохранить')
    expect(page().find('[data-testid="editor-topic"]').exists()).toBe(false)
    expect(page().find('[data-testid="editor-preview"]').exists()).toBe(false)
    expect(page().text()).toContain('Правка поста')
  })

  it('sends nothing while the author types and keeps the edit in the browser', async () => {
    const saveEdit = vi.fn(async (_: PostEditInput): Promise<PostEditOutcome> => ({ status: 'saved', path }))
    const publish = await mountEditing(saveEdit)
    await type('Коты спят весь день.')
    await vi.advanceTimersByTimeAsync(5000)
    await flushPromises()

    expect(saveEdit).not.toHaveBeenCalled()
    expect(publish).not.toHaveBeenCalled()
    expect(saveState().text()).toBe('Есть несохранённые правки — они в этом браузере')
    expect(unsaved()).toBe(true)
    expect(editKeys()).toHaveLength(1)
    expect(JSON.parse(localStorage.getItem(editKeys()[0]!)!)).toMatchObject({ revision: 3, title: 'Коты' })
    // An edit is never taken for a draft of the drafts' autosave.
    expect(Object.keys(localStorage).some((key) => key.startsWith('posts.draft'))).toBe(false)
  })

  it('saves once with «Сохранить», naming the revision, and forgets the browser’s copy', async () => {
    const saveEdit = vi.fn(async (_: PostEditInput): Promise<PostEditOutcome> => ({ status: 'saved', path }))
    await mountEditing(saveEdit)
    await type('Коты спят весь день.')
    await clickPublish()

    expect(saveEdit).toHaveBeenCalledTimes(1)
    expect(saveEdit.mock.calls[0]![0]).toMatchObject({
      postId,
      revision: 3,
      blogId,
      title: 'Коты',
      comments: 'everyone',
      cover: null,
      // The edit carries the post's choice for search engines (ADR-0228).
      noIndex: true,
    })
    expect(saveEdit.mock.calls[0]![0].body.blocks[0]?.data).toEqual({ text: 'Коты спят весь день.' })
    expect(wrapper.emitted('saved')).toEqual([[path]])
    expect(unsaved()).toBe(false)
    expect(editKeys()).toHaveLength(0)
  })

  it('on a conflict keeps the text, overwrites nothing and offers to copy it or open the current version', async () => {
    const writeText = vi.fn(async (_: string) => undefined)
    vi.stubGlobal('navigator', { ...navigator, clipboard: { writeText } })
    const saveEdit = vi.fn(async (_: PostEditInput): Promise<PostEditOutcome> => ({ status: 'conflict' }))
    await mountEditing(saveEdit)
    await type('Моя правка')
    await clickPublish()

    expect(page().get('[data-testid="editor-edit-conflict"]').text()).toContain(
      'Пост изменили в другой вкладке',
    )
    expect(page().get('[data-testid="editor-edit-current"]').attributes('href')).toBe(path)
    expect(wrapper.emitted('saved')).toBeUndefined()
    expect(unsaved()).toBe(true)
    expect(editKeys()).toHaveLength(1)

    await page().get('[data-testid="editor-edit-copy"]').trigger('click')
    await flushPromises()
    expect(writeText).toHaveBeenCalledWith('Коты\n\nМоя правка')
    expect(useToast().toasts.map((toast) => toast.message)).toContain('Текст правки скопирован')
  })

  it('brings an unsaved edit back from the browser with the revision it was written from', async () => {
    localStorage.setItem(
      `posts.edit.${postId}:other-tab`,
      JSON.stringify({
        postId,
        revision: 2,
        title: 'Старая правка',
        body: { version: 1, blocks: [{ id: 'b0', type: 'paragraph', data: { text: 'Из браузера' } }] },
        cover: null,
        comments: 'nobody',
        noIndex: false,
        savedAt: 1,
      }),
    )
    const saveEdit = vi.fn(async (_: PostEditInput): Promise<PostEditOutcome> => ({ status: 'conflict' }))
    await mountEditing(saveEdit)

    expect(engine.options.data.blocks[0]?.data).toEqual({ text: 'Из браузера' })
    expect((page().get('[data-testid="editor-title"]').element as HTMLTextAreaElement).value).toBe(
      'Старая правка',
    )
    expect(unsaved()).toBe(true)
    // The record moved to this editor.
    expect(editKeys()).toHaveLength(1)
    expect(editKeys()[0]).not.toBe(`posts.edit.${postId}:other-tab`)
    await clickPublish()
    // Written from revision 2, the edit meets the server's conflict instead of overwriting revision 3.
    expect(saveEdit.mock.calls[0]![0]).toMatchObject({ revision: 2, comments: 'nobody', noIndex: false })
  })

  it('shows the field errors of the checks of publishing and keeps the window open', async () => {
    const saveEdit = vi.fn(async (_: PostEditInput): Promise<PostEditOutcome> => ({
      status: 'invalid',
      errors: { title: 'Заголовок слишком длинный.' },
    }))
    await mountEditing(saveEdit)
    await type('Текст')
    await clickPublish()
    expect(page().get('[data-testid="editor-title-error"]').text()).toBe('Заголовок слишком длинный.')
    expect(wrapper.emitted('saved')).toBeUndefined()
  })

  it('asks before the tab closes with unsaved edits, not after they are saved', async () => {
    const saveEdit = vi.fn(async (_: PostEditInput): Promise<PostEditOutcome> => ({ status: 'saved', path }))
    await mountEditing(saveEdit)
    const leave = () => {
      const event = new Event('beforeunload', { cancelable: true })
      window.dispatchEvent(event)
      return event.defaultPrevented
    }
    expect(leave()).toBe(false)
    await type('Правка')
    expect(leave()).toBe(true)
    await clickPublish()
    expect(leave()).toBe(false)
  })
})

// E11-10, ADR-0197: the rules of the chosen topic stand open above the post, read once the topic is chosen.
describe('PostEditor with the rules of the chosen topic', () => {
  const [games, books] = topics as [(typeof topics)[0], (typeof topics)[0]]

  async function mountWithRules(
    loadTopicRules: (id: string) => Promise<TopicRulesLookup>,
    topicId: string | null = null,
  ) {
    document.body.innerHTML = '<div id="teleports"></div><div id="app"></div>'
    wrapper = mount(PostEditor, {
      props: { topics, publish: vi.fn(), createEngine, topicId, loadTopicRules },
      attachTo: '#app',
    })
    await flushPromises()
  }

  async function choose(id: string) {
    await page().get('[data-testid="editor-topic"] button').trigger('click')
    await page().get(`[role="menuitem"][data-id="${id}"]`).trigger('click')
    await flushPromises()
  }

  const rules = () => page().find('[data-testid="editor-topic-rules"]')

  it('shows nothing without a topic and the rules once one is chosen, then nothing again without it', async () => {
    const load = vi.fn(async (id: string): Promise<TopicRulesLookup> =>
      id === books.id
        ? { status: 'found', rules: '1. Только о книгах\n2. Без спойлеров' }
        : { status: 'found', rules: null },
    )
    await mountWithRules(load)
    expect(load).not.toHaveBeenCalled()
    expect(rules().exists()).toBe(false)

    await choose(books.id)
    expect(load).toHaveBeenCalledWith(books.id)
    expect(rules().attributes('open')).toBeDefined()
    expect(rules().get('summary').text()).toBe('Правила темы «Книги»')
    expect(page().get('[data-testid="editor-topic-rules-text"]').text()).toBe(
      '1. Только о книгах\n2. Без спойлеров',
    )

    // A topic without rules shows none.
    await choose(games.id)
    expect(rules().exists()).toBe(false)
    expect(page().find('[data-testid="editor-topic-rules-loading"]').exists()).toBe(false)

    await choose('none')
    expect(rules().exists()).toBe(false)
  })

  it('reads the rules of the topic it starts with and says so while they load', async () => {
    let answer: (lookup: TopicRulesLookup) => void = () => undefined
    const load = vi.fn(() => new Promise<TopicRulesLookup>((resolve) => (answer = resolve)))
    await mountWithRules(load, books.id)
    expect(page().get('[data-testid="editor-topic-rules-loading"]').text()).toBe('Загружаем правила темы…')

    answer({ status: 'found', rules: 'Без спойлеров' })
    await flushPromises()
    expect(page().find('[data-testid="editor-topic-rules-loading"]').exists()).toBe(false)
    expect(page().get('[data-testid="editor-topic-rules-text"]').text()).toBe('Без спойлеров')
  })

  it('drops the answer for a topic no longer chosen', async () => {
    const answers = new Map<string, (lookup: TopicRulesLookup) => void>()
    const load = vi.fn((id: string) => new Promise<TopicRulesLookup>((resolve) => answers.set(id, resolve)))
    await mountWithRules(load, books.id)
    await choose(games.id)

    answers.get(games.id)!({ status: 'found', rules: 'Только об играх' })
    answers.get(books.id)!({ status: 'found', rules: 'Без спойлеров' })
    await flushPromises()
    expect(page().get('[data-testid="editor-topic-rules-text"]').text()).toBe('Только об играх')
  })

  it('says when the rules failed to load and reads them again with «Повторить»', async () => {
    const load = vi
      .fn<(id: string) => Promise<TopicRulesLookup>>()
      .mockResolvedValueOnce({ status: 'error' })
      .mockResolvedValueOnce({ status: 'found', rules: 'Без спойлеров' })
    await mountWithRules(load, books.id)
    expect(page().get('[data-testid="editor-topic-rules-error"]').text()).toContain(
      'Не удалось загрузить правила темы.',
    )

    await page().get('[data-testid="editor-topic-rules-retry"]').trigger('click')
    await flushPromises()
    expect(load).toHaveBeenCalledTimes(2)
    expect(page().find('[data-testid="editor-topic-rules-error"]').exists()).toBe(false)
    expect(page().get('[data-testid="editor-topic-rules-text"]').text()).toBe('Без спойлеров')
  })
})
