import { describe, expect, it } from 'vitest'
import {
  blockHotkeys,
  comboKeys,
  comboText,
  editorHotkeys,
  fenceBlock,
  inlineMarkup,
  isApplePlatform,
  markerBlock,
  matchesCombo,
  reservedCombos,
  sameCombo,
} from '../../editor/shortcuts'

// Markdown shortcuts and hotkeys of the editor (E05-25, ADR-0161): which marker gives which block, which marked text
// becomes bold or italic, and that no combination of the editor is one the browser or the system keeps. Typing the
// markers in Editor.js is e2e/editor-shortcuts.spec.ts.
describe('markdown markers', () => {
  it('turns a marker and a space at the start of a text block into its block', () => {
    expect(markerBlock('## ')).toEqual({ type: 'header', level: 2 })
    expect(markerBlock('# ')).toEqual({ type: 'header', level: 2 })
    expect(markerBlock('### ')).toEqual({ type: 'header', level: 3 })
    expect(markerBlock('- ')).toEqual({ type: 'list', style: 'unordered' })
    expect(markerBlock('* ')).toEqual({ type: 'list', style: 'unordered' })
    expect(markerBlock('1. ')).toEqual({ type: 'list', style: 'ordered' })
    expect(markerBlock('> ')).toEqual({ type: 'quote' })
    // The browser types a space at the end of a field as a non-breaking one.
    expect(markerBlock('##' + String.fromCharCode(0xa0))).toEqual({ type: 'header', level: 2 })
  })

  it('leaves a marker without its space, after other text, or unknown as plain text', () => {
    expect(markerBlock('##')).toBeNull()
    expect(markerBlock('Текст - ')).toBeNull()
    expect(markerBlock(' ## ')).toBeNull()
    expect(markerBlock('#### ')).toBeNull()
    expect(markerBlock('2. ')).toBeNull()
    expect(markerBlock('constructor ')).toBeNull()
    expect(markerBlock('')).toBeNull()
  })

  it('turns --- and ``` on Enter into a delimiter and code, with the language when it is known', () => {
    expect(fenceBlock('---')).toEqual({ type: 'delimiter' })
    expect(fenceBlock('```')).toEqual({ type: 'code', language: 'plain' })
    expect(fenceBlock('```python')).toEqual({ type: 'code', language: 'python' })
    expect(fenceBlock('```brainfuck')).toEqual({ type: 'code', language: 'plain' })
    expect(fenceBlock('--- текст')).toBeNull()
    expect(fenceBlock('--')).toBeNull()
    expect(fenceBlock('Текст')).toBeNull()
  })
})

describe('inline markup', () => {
  it('makes **text** bold and *text* or _text_ italic as the closing mark is typed', () => {
    expect(inlineMarkup('Это **важно**')).toEqual({ start: 4, content: 'важно', mark: 'bold' })
    expect(inlineMarkup('**два слова**')).toEqual({ start: 0, content: 'два слова', mark: 'bold' })
    expect(inlineMarkup('Это *курсив*')).toEqual({ start: 4, content: 'курсив', mark: 'italic' })
    expect(inlineMarkup('(_курсив_')).toEqual({ start: 1, content: 'курсив', mark: 'italic' })
    expect(inlineMarkup('*a*')).toEqual({ start: 0, content: 'a', mark: 'italic' })
  })

  it('waits for the second closing star of bold and leaves marks inside words or around spaces', () => {
    expect(inlineMarkup('**важно*')).toBeNull()
    expect(inlineMarkup('snake_case_')).toBeNull()
    expect(inlineMarkup('2*3*')).toBeNull()
    expect(inlineMarkup('* список *')).toBeNull()
    expect(inlineMarkup('** **')).toBeNull()
    expect(inlineMarkup('**')).toBeNull()
    expect(inlineMarkup('текст')).toBeNull()
  })
})

describe('hotkeys', () => {
  const all = [...blockHotkeys, ...editorHotkeys]

  for (const platform of ['other', 'mac'] as const) {
    it(`uses no combination the browser or the system keeps (${platform})`, () => {
      const clashes = all.filter((hotkey) =>
        reservedCombos[platform].some((combo) => sameCombo(combo, hotkey.combo)),
      )
      expect(clashes.map((hotkey) => comboText(hotkey.combo, platform === 'mac'))).toEqual([])
    })
  }

  it('gives every action its own combination and holds a modifier with every key', () => {
    for (const [index, hotkey] of all.entries()) {
      expect(hotkey.combo.mod).toBe(true)
      expect(all.findIndex((other) => sameCombo(other.combo, hotkey.combo))).toBe(index)
    }
  })

  it('keeps the browser combinations it must not take in the reserved lists', () => {
    const reserved = (platform: 'mac' | 'other', text: string) =>
      reservedCombos[platform].some((combo) => comboText(combo, platform === 'mac') === text)
    for (const text of ['Ctrl+T', 'Ctrl+W', 'Ctrl+N', 'Ctrl+Tab', 'Ctrl+L', 'Ctrl+D', 'Ctrl+P', 'Ctrl+S']) {
      expect(reserved('other', text)).toBe(true)
    }
    for (const text of [
      'Ctrl+F',
      'Ctrl+H',
      'Ctrl+J',
      'Ctrl+Shift+N',
      'Ctrl+Shift+T',
      'Ctrl+Shift+W',
      'Alt+F4',
      'F5',
    ]) {
      expect(reserved('other', text)).toBe(true)
    }
    for (const text of ['Cmd+Q', 'Cmd+H', 'Cmd+M', 'Cmd+W', 'Cmd+Shift+3', 'Cmd+Option+H', 'F11']) {
      expect(reserved('mac', text)).toBe(true)
    }
  })

  it('reads Ctrl on Windows and Linux and ⌘ on a Mac, by the key’s position', () => {
    const heading = blockHotkeys.find((hotkey) => hotkey.target.type === 'header')!.combo
    const press = (init: KeyboardEventInit) =>
      new KeyboardEvent('keydown', { code: 'Digit2', key: '2', ...init })
    expect(matchesCombo(press({ ctrlKey: true, altKey: true }), heading, false)).toBe(true)
    expect(matchesCombo(press({ metaKey: true, altKey: true, key: '™' }), heading, true)).toBe(true)
    expect(matchesCombo(press({ ctrlKey: true, altKey: true }), heading, true)).toBe(false)
    expect(matchesCombo(press({ ctrlKey: true }), heading, false)).toBe(false)
    expect(matchesCombo(press({ ctrlKey: true, altKey: true, shiftKey: true }), heading, false)).toBe(false)
    // AltGr is Ctrl+Alt on Windows: AltGr+2 that types ² is the character, not a heading.
    expect(matchesCombo(press({ ctrlKey: true, altKey: true, key: '²' }), heading, false)).toBe(false)
  })

  it('names the keys for the platform and in words for a screen reader', () => {
    const combo = { mod: true, alt: true, code: 'Digit2' }
    expect(comboKeys(combo, false)).toEqual(['Ctrl', 'Alt', '2'])
    expect(comboKeys(combo, true)).toEqual(['⌥', '⌘', '2'])
    expect(comboText(combo, false)).toBe('Ctrl+Alt+2')
    expect(comboText(combo, true)).toBe('Cmd+Option+2')
    expect(comboKeys({ mod: true, shift: true, code: 'ArrowUp' }, false)).toEqual(['Ctrl', 'Shift', '↑'])
    expect(comboKeys({ mod: true, code: 'Slash' }, true)).toEqual(['⌘', '/'])
  })

  it('tells a Mac, an iPhone and an iPad from other systems', () => {
    expect(isApplePlatform({ platform: 'MacIntel', userAgent: '' })).toBe(true)
    expect(isApplePlatform({ platform: 'iPhone', userAgent: '' })).toBe(true)
    expect(isApplePlatform({ platform: 'Win32', userAgent: '' })).toBe(false)
    expect(isApplePlatform({ platform: 'Linux x86_64', userAgent: '' })).toBe(false)
  })
})
