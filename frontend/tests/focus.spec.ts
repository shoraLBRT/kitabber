import { afterEach, describe, expect, it } from 'vitest'
import { focusableIn, keepFocus, trapTab } from '../utils/focus'

// Keyboard focus helpers (E02-04, E02-11).

function page(html: string): HTMLElement {
  document.body.innerHTML = html
  return document.body.firstElementChild as HTMLElement
}
const ids = (root: HTMLElement) => focusableIn(root).map((element) => element.id)

afterEach(() => {
  document.body.innerHTML = ''
})

describe('focusableIn', () => {
  it('leaves out what is not drawn: as the last of a dialog it would let Tab out', () => {
    const root = page('<div><input id="a"><button id="b">Отмена</button></div>')
    const cancel = root.querySelector<HTMLElement>('#b')!
    cancel.checkVisibility = () => false
    expect(ids(root)).toEqual(['a'])

    const input = root.querySelector<HTMLElement>('#a')!
    input.focus()
    const tab = new KeyboardEvent('keydown', { key: 'Tab', cancelable: true })
    trapTab(tab, root)
    expect(tab.defaultPrevented).toBe(true)
    expect(document.activeElement).toBe(input)
  })

  it('takes the chosen button of a radio group, or every one while none is chosen', () => {
    const radios = (checked: string) =>
      `<div><input type="radio" name="x" id="a" ${checked}><input type="radio" name="x" id="b"></div>`
    expect(ids(page(radios('checked')))).toEqual(['a'])
    expect(ids(page(radios('')))).toEqual(['a', 'b'])
  })
})

describe('keepFocus', () => {
  it('gives the focus to what came in place of the pressed button', async () => {
    const root = page('<div><button id="fold">Свернуть</button></div>')
    root.querySelector<HTMLElement>('#fold')!.focus()
    root.innerHTML = '<button id="unfold">Развернуть</button>'
    await keepFocus(root, 'button')
    expect(document.activeElement?.id).toBe('unfold')
  })

  it('leaves a focus that is somewhere already', async () => {
    const root = page('<div><button id="a">А</button><button id="b">Б</button></div>')
    root.querySelector<HTMLElement>('#b')!.focus()
    await keepFocus(root, 'button')
    expect(document.activeElement?.id).toBe('b')
  })
})
