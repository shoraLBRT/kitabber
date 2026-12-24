// The editing engine behind BlockEditor (E05-01, ADR-0026): Editor.js in the app, a fake in component tests. The
// component speaks the schema format (document.ts) and asks the engine only for what undo, redo and the caret need.
import type { OutputData, ToolConstructable } from '@editorjs/editorjs'
import { caretOffsetIn, placeCaret } from './caret'
import { continueAfterDelimiter, DelimiterTool, removeSelectedDelimiter } from './delimiter'
import type { Caret } from './history'
import { HeaderTool } from './header'
import { cleanPastedHtml } from './inline'
import { ListTool } from './list'
import { watchMenu } from './menu'
import { markdownShortcuts } from './shortcuts'
import { moveBlocks } from './move'
import { ImageTool, type ImageToolConfig, type ImageUpload } from './image'
import { GalleryTool } from './gallery'
import { VideoTool } from './video'
import type { VideoConfig } from './video-processing'
import { AudioTool, FileTool, type AttachmentToolConfig } from './attachment'
import { EmbedTool } from './embed'
import { LinkCardTool } from './link-card'
import { EmbeddedPostTool } from './embedded-post'
import { CodeTool } from './code'
import { CalloutTool, SpoilerTool, WarningTool } from './note'
import { FormulaTool } from './formula'
import { acceptTables, TableTool, tableType, type TableData } from './table'
import { PollTool } from './poll'
import { NumberTool, PersonTool, type PersonToolConfig } from './person'
import { acceptFiles, type FileBlock } from './files'
import { QuoteTool } from './quote'
import { TextTool } from './text'
import { LinkTool, MarkerTool } from './tools'
import { FootnotesTool, FootnoteTool } from './footnotes'
import { InlineFormulaTool, watchFormulas } from './inline-formula'
import { t } from '../i18n'

/** The floating panel of a text that holds no footnotes (ADR-0152): a table's cell, a footnote's own text. */
const plainInlineTools = ['bold', 'italic', 'marker', 'link', 'inlineFormula']

/** The floating panel of every other text field: the same and «Сноска» (E05-27, ADR-0152). */
const inlineTools = [...plainInlineTools, 'footnote']

export interface EngineOptions {
  holder: HTMLElement
  data: OutputData
  placeholder: string
  /** Called after the content changed (typing, a block added or removed). */
  onChange: () => void
  /** Uploads a picked picture for the «Фото» block (E05-06); without it the block reports every upload failed. */
  uploadImage?: (file: File) => Promise<ImageUpload>
  /** Uploads a video for the «Видео» block and follows its processing (E06-14); without it every upload fails. */
  video?: VideoConfig
  /** Uploads the file of an «Аудио» or «Файл» block (E05-18); without it every upload fails. */
  attachment?: AttachmentToolConfig
  /** Says that pasted or dropped files were refused (E05-11): the editor shows it as a toast. */
  onRefused?: (message: string) => void
  /** Records the literal text before a markdown shortcut changes it (E05-25, ADR-0161): undo then brings it back. */
  beforeShortcut?: () => Promise<void>
}

export interface EditorEngine {
  save(): Promise<OutputData>
  render(data: OutputData): Promise<void>
  /** The block with the caret and the text offset in it, or null when the caret is outside the editor. */
  caret(): Caret | null
  setCaret(caret: Caret): void
  /** Opens the block menu at the caret's block (at the last block when the caret is outside): the phone's «+». */
  openBlockMenu(): void
  /** Makes the selection bold or italic, or takes it off, as the floating panel does: the phone's «Ж» and «К». */
  format(mark: InlineMark): void
  /** Adds a «Фото» block after the caret's block (at the end when the caret is outside) and uploads `file` into it. */
  addImage(file: File): void
  destroy(): void
}

export type InlineMark = 'bold' | 'italic'

export type CreateEngine = (options: EngineOptions) => Promise<EditorEngine>

// The labels of the Editor.js interface, from the dictionary (E02-10). Tools of later tasks add theirs.
const messages = {
  ui: {
    blockTunes: { toggler: { 'Click to tune': t('editor.tune'), 'or drag to move': t('editor.dragToMove') } },
    inlineToolbar: { converter: { 'Convert to': t('editor.convertTo') } },
    toolbar: { toolbox: { Add: t('editor.addBlock') } },
    popover: {
      Filter: t('editor.search'),
      'Nothing found': t('editor.nothingFound'),
      'Convert to': t('editor.convertTo'),
    },
  },
  toolNames: {
    Text: t('editor.text'),
    Heading: t('editor.heading'),
    Subheading: t('editor.subheading'),
    'Bulleted list': t('editor.bulletedList'),
    'Numbered list': t('editor.numberedList'),
    Quote: t('editor.quote'),
    Delimiter: t('editor.delimiter'),
    Image: t('editor.image'),
    Gallery: t('editor.galleryBlock'),
    Video: t('editor.videoBlock'),
    Audio: t('editor.audioBlock'),
    File: t('editor.fileBlock'),
    Embed: t('editor.embedBlock'),
    'Link card': t('editor.linkCardBlock'),
    Code: t('editor.codeBlock'),
    Poll: t('editor.pollBlock'),
    Callout: t('editor.calloutBlock'),
    Warning: t('editor.warningBlock'),
    Spoiler: t('editor.spoilerBlock'),
    Formula: t('editor.formulaBlock'),
    Table: t('editor.tableBlock'),
    Person: t('editor.personBlock'),
    Number: t('editor.numberBlock'),
    Bold: t('editor.bold'),
    Italic: t('editor.italic'),
    Marker: t('editor.marker'),
    Link: t('editor.link'),
    Footnote: t('editor.footnote'),
    'Inline formula': t('editor.inlineFormula'),
  },
  blockTunes: {
    delete: { Delete: t('editor.delete'), 'Click to delete': t('editor.clickToDelete') },
    moveUp: { 'Move up': t('editor.moveUp') },
    moveDown: { 'Move down': t('editor.moveDown') },
  },
}

/** Editor.js, loaded on demand: it touches the DOM, so it never runs on the server. */
export const createEditorJs: CreateEngine = async ({
  holder,
  data,
  placeholder,
  onChange,
  uploadImage,
  video,
  attachment,
  onRefused,
  beforeShortcut,
}) => {
  const { default: EditorJS } = await import('@editorjs/editorjs')
  const editor = new EditorJS({
    holder,
    data,
    placeholder,
    autofocus: true,
    minHeight: 0,
    i18n: { messages },
    tools: {
      // The text block in place of the built-in paragraph, whose sanitize drops markup converted into it (ADR-0044).
      // An empty paragraph is kept, so block indexes of the saved document match the editor's (undo, caret).
      paragraph: {
        class: TextTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
        config: { preserveBlank: true },
      },
      // «Заголовок» (H2) and «Подзаголовок» (H3), E05-03: one tool with two entries in the block menu. The same inline
      // tools as the text block: Editor.js cleans converted text by the target's tools, so text↔heading keeps markup.
      header: {
        class: HeaderTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      // «Маркированный список» and «Нумерованный список», E05-04: one tool with two entries, items nest one level.
      list: {
        class: ListTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      // «Цитата», E05-05: the text and the caption of its source in two fields, each with the inline tools.
      quote: {
        class: QuoteTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      // «Разделитель», E05-05: no content; removed by one key (delimiter.ts).
      delimiter: { class: DelimiterTool as unknown as ToolConstructable },
      // «Фото», E05-06: one uploaded image with a caption (image.ts).
      image: {
        class: ImageTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
        config: { upload: uploadImage ?? (async () => ({ status: 'error' })) } satisfies ImageToolConfig,
      },
      // «Галерея», E05-12: several pictures added in a batch, reordered, with one caption (gallery.ts).
      gallery: {
        class: GalleryTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
        config: { upload: uploadImage ?? (async () => ({ status: 'error' })) } satisfies ImageToolConfig,
      },
      // «Видео», E06-14: one uploaded video, its processing and then its poster, with a caption (video.ts).
      video: {
        class: VideoTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
        ...(video ? { config: video } : {}),
      },
      // «Аудио» and «Файл», E05-18: one uploaded audio file in the browser's player with a caption, or one attached
      // document shown with its name, size and type (attachment.ts, ADR-0158).
      audio: {
        class: AudioTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
        ...(attachment ? { config: attachment } : {}),
      },
      file: {
        class: FileTool as unknown as ToolConstructable,
        ...(attachment ? { config: attachment } : {}),
      },
      // «Эмбед», E05-14: the content of a service of the allow list by its link, or a card (embed.ts, ADR-0140).
      embed: {
        class: EmbedTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      // «Ссылка-карточка», E05-13: a link as a card the server makes, or a plain address (link-card.ts, ADR-0144). The
      // document calls it `link`; this name is taken by the inline link tool below.
      linkCard: { class: LinkCardTool as unknown as ToolConstructable },
      // «Встроенный пост», E05-20: the address of a post of this site pasted into the text becomes its card; the block
      // keeps the id alone (embedded-post.ts, ADR-0160). Not in the block menu.
      embeddedPost: { class: EmbeddedPostTool as unknown as ToolConstructable },
      // «Код», E05-15: plain text in a monospace field and its language; the post page highlights it (code.ts, ADR-0145).
      code: { class: CodeTool as unknown as ToolConstructable },
      // «Опрос», E05-16: a question, its options and settings; the server gives the ids and keeps the votes (poll.ts,
      // ADR-0146).
      poll: { class: PollTool as unknown as ToolConstructable },
      // «Врезка», «Предупреждение» and «Спойлер», E05-17: one text field with the inline tools in a box; the post page
      // opens a spoiler by a click (note.ts, ADR-0147).
      callout: {
        class: CalloutTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      warning: {
        class: WarningTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      spoiler: {
        class: SpoilerTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      // «Формула», E05-26: LaTeX source and its live preview, drawn by KaTeX loaded lazily (formula.ts, ADR-0151).
      formula: { class: FormulaTool as unknown as ToolConstructable },
      // «Таблица», E05-28: rows of cells with the inline tools, rows and columns added and removed under it; a table
      // pasted from the clipboard becomes one (table.ts, ADR-0153). A cell has no «Сноска»: a table holds no footnotes.
      table: {
        class: TableTool as unknown as ToolConstructable,
        inlineToolbar: plainInlineTools,
      },
      // «Персона» and «Число», E05-19: a person's card with an optional photo, a name and a caption; a big value with a
      // caption (person.ts, ADR-0159). The photo goes through the upload of the «Фото» block.
      person: {
        class: PersonTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
        config: { upload: uploadImage ?? (async () => ({ status: 'error' })) } satisfies PersonToolConfig,
      },
      number: {
        class: NumberTool as unknown as ToolConstructable,
        inlineToolbar: inlineTools,
      },
      marker: { class: MarkerTool as unknown as ToolConstructable, shortcut: 'CMD+SHIFT+M' },
      // The same name as the built-in link tool, so it takes its place.
      link: { class: LinkTool as unknown as ToolConstructable },
      // «Сноска» on the panel and «Источники», the list it fills at the end of the document (footnotes.ts, ADR-0152).
      // The list is not in the block menu; its texts have the panel without «Сноска»: a footnote has no footnotes.
      // «Формула в строке», E05-26b: the selected text becomes a formula drawn in the line (inline-formula.ts, ADR-0151).
      inlineFormula: { class: InlineFormulaTool as unknown as ToolConstructable },
      footnote: { class: FootnoteTool as unknown as ToolConstructable },
      footnotes: {
        class: FootnotesTool as unknown as ToolConstructable,
        inlineToolbar: plainInlineTools,
      },
    },
    onChange: (api, event) => {
      for (const change of Array.isArray(event) ? event : [event]) {
        if (change.type === 'block-added') continueAfterDelimiter(api, change.detail.target)
      }
      onChange()
    },
  })
  await editor.isReady
  // A pasted table is taken first, before its HTML is cleaned into paragraphs (cleanTransfers) or its picture taken as a
  // file (acceptFiles): it goes after the caret's block, or in place of an empty text block.
  const stopTables = acceptTables(holder, (table: TableData) => {
    const current = editor.blocks.getCurrentBlockIndex()
    const block = current < 0 ? undefined : editor.blocks.getBlockByIndex(current)
    const replace = block?.name === 'paragraph' && block.isEmpty
    const at = current < 0 ? editor.blocks.getBlocksCount() : replace ? current : current + 1
    editor.blocks.insert(tableType, table, undefined, at, true, replace)
  })
  const stopCleaning = cleanTransfers(holder)
  const stopPlacing = placeToolbarAbove(holder)
  const stopRemoving = removeSelectedDelimiter(holder, editor)
  const stopMoving = moveBlocks(holder, editor)
  const stopSearching = watchMenu(holder, messages.ui.popover.Filter, t('editor.addBlock'))
  const stopMarking = markAtCaret(holder)
  const stopFormulas = watchFormulas(holder)
  // Markdown shortcuts and the block hotkeys, E05-25 (shortcuts.ts, ADR-0161).
  const stopShortcuts = markdownShortcuts(holder, editor, beforeShortcut)

  // Each block is added without the caret and given its files at once, so its picker does not open (rendered()).
  const insertFiles = (blocks: FileBlock[], at: number) => {
    blocks.forEach((item, offset) => {
      const block = editor.blocks.insert(item.type, {}, undefined, at + offset, false)
      if (item.type === 'gallery') block.call('addFiles', item.files as unknown as object)
      else block.call('uploadFile', item.file as unknown as object)
    })
  }
  const stopAccepting = acceptFiles(holder, {
    current: () => editor.blocks.getCurrentBlockIndex(),
    insert: insertFiles,
    refuse: (message) => onRefused?.(message),
  })

  const inputOf = (index: number): HTMLElement | null => {
    const block = editor.blocks.getBlockByIndex(index)
    return block?.holder.querySelector<HTMLElement>('[contenteditable="true"]') ?? null
  }

  return {
    save: () => editor.save(),
    render: (next) => editor.render(next),
    caret() {
      const block = editor.blocks.getCurrentBlockIndex()
      if (block < 0) return null
      const input = inputOf(block)
      const offset = input ? caretOffsetIn(input, window.getSelection()) : null
      return { block, offset: offset ?? 0 }
    },
    setCaret({ block, offset }) {
      const count = editor.blocks.getBlocksCount()
      if (count === 0) return
      const index = Math.min(Math.max(block, 0), count - 1)
      // setToBlock makes it the current block of Editor.js; placeCaret then sets the exact offset across markup.
      editor.caret.setToBlock(index, 'start')
      const input = inputOf(index)
      if (input) placeCaret(input, offset)
    },
    openBlockMenu() {
      if (editor.blocks.getBlocksCount() === 0) return
      if (editor.blocks.getCurrentBlockIndex() < 0) editor.caret.setToLastBlock('end')
      editor.toolbar.toggleToolbox(true)
    },
    format(mark) {
      // The bold and italic tools built into Editor.js do the same; only a selection inside the blocks is changed.
      const selection = window.getSelection()
      const node = selection && selection.rangeCount > 0 ? selection.anchorNode : null
      if (node && holder.contains(node)) window.document.execCommand(mark)
    },
    addImage(file) {
      const current = editor.blocks.getCurrentBlockIndex()
      insertFiles([{ type: 'image', file }], current < 0 ? editor.blocks.getBlocksCount() : current + 1)
    },
    destroy() {
      stopCleaning()
      stopPlacing()
      stopRemoving()
      stopMoving()
      stopSearching()
      stopMarking()
      stopFormulas()
      stopShortcuts()
      stopAccepting()
      stopTables()
      editor.destroy()
    },
  }
}

/**
 * Pasted or dropped HTML is cleaned before Editor.js reads it (E05-02): Editor.js splits it into paragraphs and keeps
 * the tags of its tools, but loses the formatting Word and Google Docs give by styles and keeps the text of unknown
 * elements. The text/html of the clipboard is replaced by cleanPastedHtml for this event only.
 */
function cleanTransfers(holder: HTMLElement): () => void {
  const clean = (event: Event) => {
    const data =
      event instanceof ClipboardEvent
        ? event.clipboardData
        : event instanceof DragEvent
          ? event.dataTransfer
          : null
    if (!data) return
    const html = data.getData('text/html')
    if (!html.trim()) return
    const cleaned = cleanPastedHtml(html)
    const read = data.getData.bind(data)
    Object.defineProperty(data, 'getData', {
      configurable: true,
      value: (type: string) => (type === 'text/html' ? cleaned : read(type)),
    })
  }
  holder.addEventListener('paste', clean, true)
  holder.addEventListener('drop', clean, true)
  return () => {
    holder.removeEventListener('paste', clean, true)
    holder.removeEventListener('drop', clean, true)
  }
}

const caretMarks: Record<string, InlineMark> = { KeyB: 'bold', KeyI: 'italic' }

/**
 * Ctrl+B and Ctrl+I (Cmd on a Mac) with no selection turn bold or italic on for the text typed next (#387). Editor.js
 * reads these keys on the document and, once a block is its current one, prevents the browser's own command and asks
 * its inline toolbar instead; with a bare caret the toolbar is not open, so the key was lost — in a new list item as
 * soon as Editor.js had made the list current (a pause after Enter). The command is given here, before Editor.js sees
 * the key; a selection is still Editor.js's (its toolbar is open then). The keys are read by position, so they work
 * in the Russian layout too.
 */
export function markAtCaret(holder: HTMLElement): () => void {
  const mark = (event: KeyboardEvent) => {
    if (!(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey || event.isComposing) return
    const name = caretMarks[event.code]
    const target = event.target instanceof HTMLElement ? event.target : null
    const selection = window.getSelection()
    if (!name || !target?.isContentEditable || !selection?.isCollapsed || selection.rangeCount === 0) return
    if (!target.contains(selection.anchorNode)) return
    event.preventDefault()
    event.stopPropagation()
    window.document.execCommand(name)
  }
  holder.addEventListener('keydown', mark, true)
  return () => holder.removeEventListener('keydown', mark, true)
}

const toolbarGap = 8

/** The top of the area the element is seen in: its nearest scrolling ancestor (the editor window's body), or 0. */
function visibleTop(element: HTMLElement): number {
  for (let node = element.parentElement; node; node = node.parentElement) {
    if (getComputedStyle(node).overflowY !== 'visible') return Math.max(0, node.getBoundingClientRect().top)
  }
  return 0
}

/**
 * Editor.js puts its inline toolbar under the selection; the panel of docs/ui/editor.md is above it, where it does
 * not cover the next lines. Each time Editor.js opens or moves the toolbar, it is moved above the selection, unless
 * there is no room above in the editor's visible area (the first line at its top edge): then it stays under. The placement
 * is on the toolbar as data-placement. The link field of a toolbar above opens upwards when it fits there, so it does
 * not cover the selected text (data-actions, BlockEditor styles).
 */
function placeToolbarAbove(holder: HTMLElement): () => void {
  const place = () => {
    const toolbar = holder.querySelector<HTMLElement>('.ce-inline-toolbar')
    const panel = toolbar?.querySelector<HTMLElement>('.ce-popover--inline > .ce-popover__container')
    const wrapper = toolbar?.offsetParent
    if (toolbar && panel) placeActions(toolbar, panel)
    const selection = window.getSelection()
    if (!toolbar || !panel || !wrapper || !selection || selection.rangeCount === 0 || selection.isCollapsed)
      return
    const range = selection.getRangeAt(0).getBoundingClientRect()
    if (range.width === 0 && range.height === 0) return
    const top = range.top - panel.getBoundingClientRect().height - toolbarGap
    const placement = top >= visibleTop(toolbar) ? 'top' : 'bottom'
    if (placement === 'top') {
      const value = `${Math.floor(top - wrapper.getBoundingClientRect().top)}px`
      if (toolbar.style.top !== value) toolbar.style.top = value
    }
    if (toolbar.dataset.placement !== placement) toolbar.dataset.placement = placement
  }
  const placeActions = (toolbar: HTMLElement, panel: HTMLElement) => {
    const actions = toolbar.querySelector<HTMLElement>('.ce-popover--nested-level-1 .ce-popover__container')
    if (!actions) return
    const room = panel.getBoundingClientRect().top - actions.getBoundingClientRect().height - toolbarGap
    const direction = toolbar.dataset.placement === 'top' && room >= visibleTop(toolbar) ? 'top' : 'bottom'
    if (toolbar.dataset.actions !== direction) toolbar.dataset.actions = direction
  }
  // Editor.js sets the toolbar's style when it opens and moves it; the observer runs before the next paint.
  const observer = new MutationObserver(place)
  observer.observe(holder, {
    subtree: true,
    childList: true,
    attributes: true,
    attributeFilter: ['style', 'hidden'],
  })
  return () => observer.disconnect()
}
