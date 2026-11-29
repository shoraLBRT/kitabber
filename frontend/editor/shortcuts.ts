// Markdown shortcuts and hotkeys of the block editor (E05-25, ADR-0161). A marker typed at the start of a text block
// turns it into a block once a space follows it (`## ` a heading, `- ` a list, `> ` a quote…), `---` and ``` ``` ```
// turn it into a delimiter or code on Enter, and `**text**`, `*text*`, `_text_` become bold or italic as the closing
// mark is typed. Before each change the literal text is recorded as a history step of its own, so Ctrl+Z right after
// it brings the typed marker back. Ctrl+Alt+0/2/3 (⌘⌥ on a Mac) make the block text, a heading or a subheading,
// Ctrl+Shift+7/8 a numbered or a bulleted list. Every combination of the editor is listed here once: the handlers, the
// «Горячие клавиши» help and the test against the combinations the browser and the system keep read the same list.
import type { API, BlockAPI } from '@editorjs/editorjs'
import { isCodeLanguage, type CodeLanguage } from '../utils/code-languages'
import { caretOffsetIn } from './caret'
import { t } from '../i18n'

export type BlockTarget =
  | { type: 'paragraph' }
  | { type: 'header'; level: 2 | 3 }
  | { type: 'list'; style: 'unordered' | 'ordered' }
  | { type: 'quote' }
  | { type: 'delimiter' }
  | { type: 'code'; language: CodeLanguage }

const paragraph: BlockTarget = { type: 'paragraph' }
const heading: BlockTarget = { type: 'header', level: 2 }
const subheading: BlockTarget = { type: 'header', level: 3 }
const bulleted: BlockTarget = { type: 'list', style: 'unordered' }
const numbered: BlockTarget = { type: 'list', style: 'ordered' }
const quote: BlockTarget = { type: 'quote' }

/** The markers a space completes; `#` is a heading too, as the post's title is the only H1. */
const spaceMarkers = new Map<string, BlockTarget>([
  ['#', heading],
  ['##', heading],
  ['###', subheading],
  ['-', bulleted],
  ['*', bulleted],
  ['1.', numbered],
  ['>', quote],
])

const nbsp = new RegExp(String.fromCharCode(0xa0), 'g')

/**
 * The block a text block becomes when `before`, its text before the caret with the space just typed, is a marker and
 * nothing else; null otherwise. A marker after other text is plain text.
 */
export function markerBlock(before: string): BlockTarget | null {
  const text = before.replace(nbsp, ' ')
  if (!text.endsWith(' ')) return null
  return spaceMarkers.get(text.slice(0, -1)) ?? null
}

/** The block a text block whose whole text is `text` becomes on Enter: `---` a delimiter, ``` ``` ``` (with a language) code. */
export function fenceBlock(text: string): BlockTarget | null {
  const value = text.replace(nbsp, ' ').trim()
  if (value === '---') return { type: 'delimiter' }
  const fence = /^```([\w+#-]*)$/.exec(value)
  if (!fence) return null
  const language = fence[1]!.toLowerCase()
  return { type: 'code', language: isCodeLanguage(language) ? language : 'plain' }
}

export interface InlineMatch {
  /** Where the marked text begins in `before`, its opening mark included. */
  start: number
  content: string
  mark: 'bold' | 'italic'
}

// The opening mark starts the text or follows a space or punctuation, not a letter or a digit: snake_case_names and
// 2*3*4 stay as they are. The content neither starts nor ends with a space.
const inlinePatterns: [RegExp, InlineMatch['mark']][] = [
  [/(?:^|[^\p{L}\p{N}*])(\*\*([^*\s]|[^*\s][^*]*[^*\s])\*\*)$/u, 'bold'],
  [/(?:^|[^\p{L}\p{N}*])(\*([^*\s]|[^*\s][^*]*[^*\s])\*)$/u, 'italic'],
  [/(?:^|[^\p{L}\p{N}_])(_([^_\s]|[^_\s][^_]*[^_\s])_)$/u, 'italic'],
]

/** The marked text `before` (the text before the caret, the closing mark just typed) ends with, or null. */
export function inlineMarkup(before: string): InlineMatch | null {
  for (const [pattern, mark] of inlinePatterns) {
    const match = pattern.exec(before)
    if (match) return { start: before.length - match[1]!.length, content: match[2]!, mark }
  }
  return null
}

/** A key combination: `mod` is Ctrl, or ⌘ on a Mac. The key is `KeyboardEvent.code`, so it works in any layout. */
export interface Combo {
  mod?: boolean
  alt?: boolean
  shift?: boolean
  code: string
}

export interface Hotkey {
  combo: Combo
  label: string
}

export interface BlockHotkey extends Hotkey {
  target: BlockTarget
}

/** The combinations of Google Docs: Ctrl+Alt+0/2/3 for text and the headings, Ctrl+Shift+7/8 for the lists. */
export const blockHotkeys: BlockHotkey[] = [
  { combo: { mod: true, alt: true, code: 'Digit0' }, target: paragraph, label: t('editor.text') },
  { combo: { mod: true, alt: true, code: 'Digit2' }, target: heading, label: t('editor.heading') },
  { combo: { mod: true, alt: true, code: 'Digit3' }, target: subheading, label: t('editor.subheading') },
  { combo: { mod: true, shift: true, code: 'Digit8' }, target: bulleted, label: t('editor.bulletedList') },
  { combo: { mod: true, shift: true, code: 'Digit7' }, target: numbered, label: t('editor.numberedList') },
]

/** The other combinations of the editor, handled where their feature lives (engine.ts, tools.ts, move.ts…). */
export const editorHotkeys: Hotkey[] = [
  { combo: { mod: true, code: 'KeyB' }, label: t('editor.bold') },
  { combo: { mod: true, code: 'KeyI' }, label: t('editor.italic') },
  { combo: { mod: true, code: 'KeyK' }, label: t('editor.link') },
  { combo: { mod: true, shift: true, code: 'KeyM' }, label: t('editor.marker') },
  { combo: { mod: true, code: 'KeyZ' }, label: t('editor.undo') },
  { combo: { mod: true, shift: true, code: 'KeyZ' }, label: t('editor.redo') },
  { combo: { mod: true, shift: true, code: 'ArrowUp' }, label: t('editor.shortcutMoveUp') },
  { combo: { mod: true, shift: true, code: 'ArrowDown' }, label: t('editor.shortcutMoveDown') },
  { combo: { mod: true, code: 'Enter' }, label: t('editor.shortcutPublish') },
  { combo: { mod: true, code: 'Slash' }, label: t('editor.shortcutHelp') },
]

export const helpHotkey = editorHotkeys[editorHotkeys.length - 1]!.combo

const sample = t('editor.shortcutsSample')

/** The markers of the help: what is typed and the key that completes it (none: the closing mark does). */
export const markdownHelp: { typed: string; key: 'space' | 'enter' | null; label: string }[] = [
  { typed: '##', key: 'space', label: t('editor.heading') },
  { typed: '###', key: 'space', label: t('editor.subheading') },
  { typed: '-', key: 'space', label: t('editor.bulletedList') },
  { typed: '1.', key: 'space', label: t('editor.numberedList') },
  { typed: '>', key: 'space', label: t('editor.quote') },
  { typed: '---', key: 'enter', label: t('editor.delimiter') },
  { typed: '```', key: 'enter', label: t('editor.codeBlock') },
  { typed: `**${sample}**`, key: null, label: t('editor.bold') },
  { typed: `*${sample}*`, key: null, label: t('editor.italic') },
]

type Platform = 'mac' | 'other'

const fKeys = Array.from({ length: 12 }, (_, index) => ({ code: `F${index + 1}` }))
const mod = (code: string, extra: Partial<Combo> = {}): Combo => ({ mod: true, code, ...extra })

/**
 * Combinations the browser or the system keeps (a page cannot cancel them, or taking them would break a habit the
 * reader relies on): tabs and windows, the address bar, bookmarks, printing, saving, finding, history, downloads, the
 * developer tools, quitting and hiding the app, screenshots and the F keys. The editor never uses one (shortcuts.spec).
 */
export const reservedCombos: Record<Platform, Combo[]> = {
  other: [
    ...[
      'KeyT',
      'KeyW',
      'KeyN',
      'Tab',
      'KeyL',
      'KeyD',
      'KeyP',
      'KeyS',
      'KeyF',
      'KeyH',
      'KeyJ',
      'KeyO',
      'KeyR',
      'KeyU',
      'KeyG',
      'KeyE',
      'KeyQ',
    ].map((code) => mod(code)),
    ...['KeyN', 'KeyT', 'KeyW', 'KeyQ', 'KeyB', 'KeyO', 'KeyI', 'KeyJ', 'KeyC', 'Delete', 'Tab', 'KeyR'].map(
      (code) => mod(code, { shift: true }),
    ),
    ...['Equal', 'Minus', 'Digit0', 'PageUp', 'PageDown'].map((code) => mod(code)),
    ...Array.from({ length: 9 }, (_, index) => mod(`Digit${index + 1}`)),
    { alt: true, code: 'F4' },
    { alt: true, code: 'Home' },
    { alt: true, code: 'ArrowLeft' },
    { alt: true, code: 'ArrowRight' },
    { mod: true, alt: true, code: 'Delete' },
    ...fKeys,
  ],
  mac: [
    ...[
      'KeyQ',
      'KeyH',
      'KeyM',
      'KeyW',
      'KeyT',
      'KeyN',
      'Tab',
      'Space',
      'KeyL',
      'KeyD',
      'KeyP',
      'KeyS',
      'KeyF',
      'KeyY',
      'KeyO',
      'KeyR',
      'KeyG',
      'KeyE',
      'Comma',
      'Backquote',
    ].map((code) => mod(code)),
    ...[
      'KeyN',
      'KeyT',
      'KeyW',
      'KeyB',
      'KeyO',
      'KeyJ',
      'KeyC',
      'KeyI',
      'KeyG',
      'KeyH',
      'BracketLeft',
      'BracketRight',
      'Delete',
      'Backspace',
    ].map((code) => mod(code, { shift: true })),
    ...['Digit3', 'Digit4', 'Digit5', 'Digit6'].map((code) => mod(code, { shift: true })),
    ...['KeyH', 'KeyM', 'KeyI', 'KeyJ', 'KeyC', 'KeyU', 'KeyD', 'Escape', 'Space'].map((code) =>
      mod(code, { alt: true }),
    ),
    ...['Equal', 'Minus', 'Digit0'].map((code) => mod(code)),
    ...Array.from({ length: 9 }, (_, index) => mod(`Digit${index + 1}`)),
    ...fKeys,
  ],
}

export function sameCombo(a: Combo, b: Combo): boolean {
  return (
    a.code === b.code &&
    Boolean(a.mod) === Boolean(b.mod) &&
    Boolean(a.alt) === Boolean(b.alt) &&
    Boolean(a.shift) === Boolean(b.shift)
  )
}

/** Whether the page runs on a Mac, an iPhone or an iPad, where the commands are on ⌘. */
export function isApplePlatform(
  nav: Pick<Navigator, 'platform' | 'userAgent'> | undefined = globalThis.navigator,
): boolean {
  if (!nav) return false
  return /mac|iphone|ipad|ipod/i.test(nav.platform || nav.userAgent)
}

/** Whether the key event is the combination: Ctrl on Windows and Linux, ⌘ on a Mac, and no other modifier. */
export function matchesCombo(event: KeyboardEvent, combo: Combo, mac = isApplePlatform()): boolean {
  if (event.code !== combo.code || event.isComposing) return false
  const command = mac ? event.metaKey && !event.ctrlKey : event.ctrlKey && !event.metaKey
  if (command !== Boolean(combo.mod)) return false
  if (event.altKey !== Boolean(combo.alt) || event.shiftKey !== Boolean(combo.shift)) return false
  // AltGr is Ctrl+Alt on Windows: in layouts where it types ², ³ or @ by a digit, that character is meant, not a block.
  if (combo.alt && !mac && /^Digit\d$/.test(combo.code) && !/^\d$/.test(event.key)) return false
  return true
}

const keyNames: Record<string, string> = {
  Slash: '/',
  Enter: 'Enter',
  ArrowUp: '↑',
  ArrowDown: '↓',
}

function keyName(code: string): string {
  return keyNames[code] ?? code.replace(/^(Key|Digit)/, '')
}

/** The keys of the combination as the help shows them: ⌘ ⌥ ⇧ on a Mac, Ctrl Alt Shift elsewhere. */
export function comboKeys(combo: Combo, mac = isApplePlatform()): string[] {
  const keys: string[] = []
  if (mac) {
    if (combo.alt) keys.push('⌥')
    if (combo.shift) keys.push('⇧')
    if (combo.mod) keys.push('⌘')
  } else {
    if (combo.mod) keys.push('Ctrl')
    if (combo.alt) keys.push('Alt')
    if (combo.shift) keys.push('Shift')
  }
  keys.push(keyName(combo.code))
  return keys
}

/** The combination in words, for a screen reader: «Cmd+Option+2», «Ctrl+Alt+2». */
export function comboText(combo: Combo, mac = isApplePlatform()): string {
  const keys: string[] = []
  if (combo.mod) keys.push(mac ? 'Cmd' : 'Ctrl')
  if (combo.alt) keys.push(mac ? 'Option' : 'Alt')
  if (combo.shift) keys.push('Shift')
  keys.push(keyName(combo.code))
  return keys.join('+')
}

/** The part of the Editor.js API the shortcuts use. */
export type ShortcutApi = Pick<API, 'blocks' | 'caret'>

/** The blocks whose text a block hotkey converts. */
const convertible = new Set(['paragraph', 'header', 'list', 'quote'])

/** Removes the first `count` characters of the element's text, across its markup. */
function removeLeadingText(element: HTMLElement, count: number) {
  const walker = element.ownerDocument.createTreeWalker(element, NodeFilter.SHOW_TEXT)
  let left = count
  for (let node = walker.nextNode(); node && left > 0; node = walker.nextNode()) {
    const text = node.textContent ?? ''
    const taken = Math.min(left, text.length)
    node.textContent = text.slice(taken)
    left -= taken
  }
}

function overridesOf(target: BlockTarget): Record<string, unknown> {
  if (target.type === 'header') return { level: target.level }
  if (target.type === 'list') return { style: target.style }
  return {}
}

/** Whether the block already is the target (the same tool and level or style). */
function isTarget(name: string, data: Record<string, unknown>, target: BlockTarget): boolean {
  if (name !== target.type) return false
  if (target.type === 'header') return data.level === target.level
  if (target.type === 'list') return data.style === target.style
  return true
}

/** Resolves when the browser is idle: after the callbacks posted before it, such as Editor.js binding a new block. */
function idle(): Promise<void> {
  return new Promise((resolve) => {
    if (typeof window.requestIdleCallback === 'function')
      window.requestIdleCallback(() => resolve(), { timeout: 2000 })
    else setTimeout(resolve)
  })
}

/** What was typed while a shortcut was being applied: text, Backspace, or Enter and the block hotkeys. */
type Typed = { text: string } | { key: 'Backspace' } | { keydown: KeyboardEventInit }

/**
 * Turns on the markers and the block hotkeys in the editor at `holder`; `beforeChange` records the literal text as a
 * history step before each change. Returns the function that turns them off.
 *
 * A change waits for the event to reach Editor.js's own handlers (a block replaced while they still run leaves
 * Editor.js without its current block) and for the literal text to be recorded. What is typed meanwhile is held back
 * and typed again into the changed block once Editor.js listens to its keys (it binds them to a new block when the
 * browser is idle), so a fast typist loses nothing, Enter works in the new block and the markers in it still work.
 */
export function markdownShortcuts(
  holder: HTMLElement,
  api: ShortcutApi,
  beforeChange: () => Promise<void> = async () => {},
): () => void {
  let busy = false
  let held: Typed[] = []

  const replay = () => {
    const doc = holder.ownerDocument
    while (!busy && held.length > 0) {
      const item = held.shift()!
      const active = doc.activeElement
      if (!(active instanceof HTMLElement) || !holder.contains(active)) continue
      if ('text' in item) doc.execCommand('insertText', false, item.text)
      else if ('key' in item) doc.execCommand('delete')
      // Enter and the block hotkeys go to the handlers again; Editor.js reads Enter by its keyCode.
      else {
        const keyCode = item.keydown.key === 'Enter' ? 13 : 0
        const init = { ...item.keydown, keyCode, bubbles: true, cancelable: true }
        active.dispatchEvent(new KeyboardEvent('keydown', init))
      }
    }
  }

  const run = (task: () => Promise<void>) => {
    if (busy) return
    busy = true
    void new Promise((resolve) => setTimeout(resolve))
      .then(beforeChange)
      .then(task)
      .catch(() => {})
      .then(idle)
      .finally(() => {
        busy = false
        replay()
      })
  }

  // The block of the field the key went to: Editor.js updates its current block a moment after Enter, so a marker
  // typed right away in the new block would be read against the block before it.
  const blockOf = (event: Event): { index: number; block: BlockAPI } | null => {
    const element =
      event.target instanceof HTMLElement ? event.target.closest<HTMLElement>('.ce-block') : null
    const id = element && holder.contains(element) ? element.dataset.id : undefined
    const block = id ? api.blocks.getById(id) : null
    const index = block ? api.blocks.getBlockIndex(block.id) : -1
    return block && index >= 0 ? { index, block } : null
  }

  /** The text field of the text block the event is in, or null. */
  const paragraphOf = (event: Event): { index: number; block: BlockAPI; field: HTMLElement } | null => {
    const field = event.target instanceof HTMLElement ? event.target : null
    if (!field?.isContentEditable || !field.classList.contains('ce-paragraph') || !holder.contains(field))
      return null
    const found = blockOf(event)
    if (!found || found.block.name !== 'paragraph') return null
    return { ...found, field }
  }

  /** Converts the block by Editor.js's own conversion (as «Преобразовать в»), keeping its text and markup. */
  const convert = async (block: BlockAPI, target: BlockTarget, caret: 'start' | 'end') => {
    const converted = await api.blocks.convert(block.id, target.type, overridesOf(target))
    const index = api.blocks.getBlockIndex(converted.id)
    if (index >= 0) api.caret.setToBlock(index, caret)
  }

  /** Puts a block without text (a delimiter, code) in place of the text block. */
  const replace = (index: number, id: string, target: BlockTarget) => {
    if (api.blocks.getBlockIndex(id) !== index) return
    if (target.type === 'code') {
      api.blocks.insert('code', { code: '', language: target.language }, undefined, index, true, true)
      api.caret.setToBlock(index, 'start')
      return
    }
    api.blocks.insert('delimiter', {}, undefined, index, false, true)
    api.blocks.insert('paragraph', { text: '' }, undefined, index + 1, true)
    api.caret.setToBlock(index + 1, 'start')
  }

  const onMarker = (event: InputEvent) => {
    const found = paragraphOf(event)
    if (!found) return
    const offset = caretOffsetIn(found.field, window.getSelection())
    if (offset === null) return
    const before = (found.field.textContent ?? '').slice(0, offset)
    const target = markerBlock(before)
    if (!target) return
    const { block, field } = found
    run(async () => {
      if (!field.isConnected || !markerBlock((field.textContent ?? '').slice(0, before.length))) return
      removeLeadingText(field, before.length)
      await convert(block, target, 'start')
    })
  }

  const onInline = (event: InputEvent) => {
    const field = event.target instanceof HTMLElement ? event.target : null
    if (!field?.isContentEditable || !holder.contains(field)) return
    const selection = window.getSelection()
    const node = selection?.anchorNode
    if (!selection?.isCollapsed || !node || node.nodeType !== Node.TEXT_NODE || !field.contains(node)) return
    const offset = selection.anchorOffset
    const match = inlineMarkup((node.textContent ?? '').slice(0, offset))
    if (!match) return
    run(async () => {
      if (!node.isConnected || !inlineMarkup((node.textContent ?? '').slice(0, offset))) return
      const doc = field.ownerDocument
      const range = doc.createRange()
      range.setStart(node, match.start)
      range.setEnd(node, offset)
      selection.removeAllRanges()
      selection.addRange(range)
      doc.execCommand('insertText', false, match.content)
      // The caret is after the inserted text: select it, mark it, and type on unmarked.
      const end = selection.rangeCount > 0 ? selection.getRangeAt(0) : null
      if (!end || end.startContainer.nodeType !== Node.TEXT_NODE || end.startOffset < match.content.length)
        return
      const marked = doc.createRange()
      marked.setStart(end.startContainer, end.startOffset - match.content.length)
      marked.setEnd(end.startContainer, end.startOffset)
      selection.removeAllRanges()
      selection.addRange(marked)
      doc.execCommand(match.mark)
      selection.collapseToEnd()
      if (doc.queryCommandState(match.mark)) doc.execCommand(match.mark)
    })
  }

  // While a shortcut is applied, typed text is held back (beforeinput covers the phone's keyboard too).
  const onBeforeInput = (event: Event) => {
    if (!busy || !(event instanceof InputEvent) || event.inputType !== 'insertText' || !event.data) return
    event.preventDefault()
    held.push({ text: event.data })
  }

  const onInput = (event: Event) => {
    if (!(event instanceof InputEvent) || event.inputType !== 'insertText' || event.isComposing) return
    const typed = event.data ?? ''
    if (typed === ' ' || typed === String.fromCharCode(0xa0)) onMarker(event)
    else if (typed.endsWith('*') || typed.endsWith('_')) onInline(event)
  }

  const onKeydown = (event: KeyboardEvent) => {
    if (event.isComposing) return
    const plain = !(event.ctrlKey || event.metaKey || event.altKey || event.shiftKey)
    if (busy) {
      const hotkey = blockHotkeys.some((item) => matchesCombo(event, item.combo))
      if ((plain && (event.key === 'Enter' || event.key === 'Backspace')) || hotkey) {
        event.preventDefault()
        event.stopPropagation()
        held.push(
          event.key === 'Backspace'
            ? { key: 'Backspace' }
            : {
                keydown: {
                  key: event.key,
                  code: event.code,
                  ctrlKey: event.ctrlKey,
                  metaKey: event.metaKey,
                  altKey: event.altKey,
                  shiftKey: event.shiftKey,
                },
              },
        )
      }
      return
    }
    if (event.key === 'Enter' && plain) {
      const found = paragraphOf(event)
      if (!found) return
      const target = fenceBlock(found.field.textContent ?? '')
      if (!target) return
      event.preventDefault()
      event.stopPropagation()
      const { index, block } = found
      run(async () => replace(index, block.id, target))
      return
    }
    const hotkey = blockHotkeys.find((item) => matchesCombo(event, item.combo))
    if (!hotkey) return
    const found = blockOf(event)
    if (!found || !convertible.has(found.block.name)) return
    event.preventDefault()
    event.stopPropagation()
    const { block } = found
    run(async () => {
      const saved = await block.save()
      const data = (saved?.data ?? {}) as Record<string, unknown>
      if (isTarget(block.name, data, hotkey.target)) return
      if (block.name === hotkey.target.type) {
        const updated = await api.blocks.update(block.id, { ...data, ...overridesOf(hotkey.target) })
        const index = api.blocks.getBlockIndex(updated.id)
        if (index >= 0) api.caret.setToBlock(index, 'end')
      } else {
        await convert(block, hotkey.target, 'end')
      }
    })
  }

  holder.addEventListener('beforeinput', onBeforeInput, true)
  holder.addEventListener('input', onInput, true)
  holder.addEventListener('keydown', onKeydown, true)
  return () => {
    held = []
    holder.removeEventListener('beforeinput', onBeforeInput, true)
    holder.removeEventListener('input', onInput, true)
    holder.removeEventListener('keydown', onKeydown, true)
  }
}
