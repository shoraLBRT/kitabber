// The «Опрос» block of the editor (E05-16, ADR-0146): a question, 2 to 10 options and two settings — «Анонимный опрос»
// (no one, the author included, sees who voted for what) and «Несколько ответов». Every field is a plain text input,
// so nothing typed becomes markup. «Добавить вариант» adds an option (Enter in the last option too) up to ten; the cross
// of an option takes it out while more than two are left. The ids the server gave the poll and its options travel in
// the block unchanged; a poll that already has votes is refused by the server when changed, and the hint says so. An
// unfinished poll (no question, fewer than two options) stays in the editor but is left out of the saved document
// (document.ts).
import type { BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import {
  pollId,
  pollMaxOptions,
  pollMinOptions,
  pollOptionMaxLength,
  pollQuestionMaxLength,
  type PollData,
  type PollOptionData,
} from '../utils/polls'
import { t } from '../i18n'

export const pollMessages = {
  question: t('editor.pollQuestion'),
  option: (n: number) => t('editor.pollOption', { n }),
  add: t('editor.pollAdd'),
  remove: (n: number) => t('editor.pollRemove', { n }),
  anonymous: t('editor.pollAnonymous'),
  multiple: t('editor.pollMultiple'),
  locked: t('editor.pollLocked'),
} as const

const pollIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M4 6h10"/><path d="M4 12h16"/><path d="M4 18h7"/></svg>'

export class PollTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Poll', icon: pollIcon }
  }

  // Enter in an option adds the next one; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly block: BlockAPI | undefined
  private readonly readOnly: boolean
  private readonly element: HTMLElement
  private readonly question: HTMLInputElement
  private readonly list: HTMLOListElement
  private readonly addButton: HTMLButtonElement
  private readonly anonymous: HTMLInputElement
  private readonly multiple: HTMLInputElement
  private readonly pollId: string

  constructor({ data, block, readOnly }: BlockToolConstructorOptions<Partial<PollData>>) {
    this.block = block
    this.readOnly = readOnly
    this.pollId = pollId(data?.poll)
    this.element = document.createElement('figure')
    this.element.classList.add('ce-poll')
    this.element.dataset.testid = 'poll-block'
    this.element.contentEditable = 'false'

    this.question = this.input(pollMessages.question, pollQuestionMaxLength)
    this.question.classList.add('ce-poll__question')
    this.question.dataset.testid = 'poll-question'
    this.question.value = typeof data?.question === 'string' ? data.question : ''

    this.list = document.createElement('ol')
    this.list.classList.add('ce-poll__options')

    this.addButton = document.createElement('button')
    this.addButton.type = 'button'
    this.addButton.classList.add('ce-poll__add')
    this.addButton.dataset.testid = 'poll-add-option'
    this.addButton.textContent = pollMessages.add
    this.addButton.disabled = readOnly
    this.addButton.addEventListener('click', () => this.addOption({ id: '', text: '' }, true))

    this.anonymous = this.checkbox(pollMessages.anonymous, data?.anonymous === true, 'poll-anonymous')
    this.multiple = this.checkbox(pollMessages.multiple, data?.multiple === true, 'poll-multiple')
    const settings = document.createElement('div')
    settings.classList.add('ce-poll__settings')
    settings.append(this.anonymous.parentElement!, this.multiple.parentElement!)

    this.element.append(this.question, this.list, this.addButton, settings)
    if (this.pollId !== '') {
      const hint = document.createElement('p')
      hint.classList.add('ce-poll__hint')
      hint.textContent = pollMessages.locked
      this.element.append(hint)
    }

    const options = Array.isArray(data?.options) ? data.options.slice(0, pollMaxOptions) : []
    for (const option of options)
      this.addOption({ id: pollId(option?.id), text: String(option?.text ?? '') }, false)
    while (this.list.children.length < pollMinOptions) this.addOption({ id: '', text: '' }, false)
    this.refresh()
  }

  render(): HTMLElement {
    return this.element
  }

  save(): PollData {
    return {
      poll: this.pollId,
      question: this.question.value,
      options: [...this.list.querySelectorAll<HTMLInputElement>('.ce-poll__option')].map((input) => ({
        id: input.dataset.optionId ?? '',
        text: input.value,
      })),
      anonymous: this.anonymous.checked,
      multiple: this.multiple.checked,
    }
  }

  // An unfinished poll stays in the editor; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  private input(label: string, maxLength: number): HTMLInputElement {
    const input = document.createElement('input')
    input.type = 'text'
    input.placeholder = label
    input.setAttribute('aria-label', label)
    input.maxLength = maxLength
    input.readOnly = this.readOnly
    input.addEventListener('input', () => this.block?.dispatchChange())
    input.addEventListener('keydown', (event) => this.onKeydown(event, input))
    // Editor.js would take a paste into the field for a paste into the document and split it into blocks.
    input.addEventListener('paste', (event) => event.stopPropagation())
    return input
  }

  private checkbox(label: string, checked: boolean, testid: string): HTMLInputElement {
    const wrap = document.createElement('label')
    wrap.classList.add('ce-poll__setting')
    const box = document.createElement('input')
    box.type = 'checkbox'
    box.checked = checked
    box.disabled = this.readOnly
    box.dataset.testid = testid
    box.addEventListener('change', () => this.block?.dispatchChange())
    wrap.append(box, document.createTextNode(label))
    return box
  }

  private addOption(option: PollOptionData, focus: boolean) {
    if (this.list.children.length >= pollMaxOptions) return
    const item = document.createElement('li')
    item.classList.add('ce-poll__item')
    const input = this.input('', pollOptionMaxLength)
    input.classList.add('ce-poll__option')
    input.dataset.testid = 'poll-option'
    input.dataset.optionId = option.id
    input.value = option.text
    const remove = document.createElement('button')
    remove.type = 'button'
    remove.classList.add('ce-poll__remove')
    remove.dataset.testid = 'poll-remove-option'
    remove.textContent = '×'
    remove.addEventListener('click', () => {
      if (this.list.children.length <= pollMinOptions) return
      item.remove()
      this.refresh()
      this.block?.dispatchChange()
    })
    item.append(input, remove)
    this.list.append(item)
    this.refresh()
    if (focus) {
      input.focus()
      this.block?.dispatchChange()
    }
  }

  // The numbers in the labels, and the buttons that may be pressed now.
  private refresh() {
    const items = [...this.list.children] as HTMLElement[]
    items.forEach((item, index) => {
      const input = item.querySelector<HTMLInputElement>('.ce-poll__option')!
      const label = pollMessages.option(index + 1)
      input.placeholder = label
      input.setAttribute('aria-label', label)
      const remove = item.querySelector<HTMLButtonElement>('.ce-poll__remove')!
      remove.setAttribute('aria-label', pollMessages.remove(index + 1))
      remove.disabled = this.readOnly || items.length <= pollMinOptions
    })
    this.addButton.disabled = this.readOnly || items.length >= pollMaxOptions
  }

  private onKeydown(event: KeyboardEvent, input: HTMLInputElement) {
    if (event.isComposing) return
    if (event.key === 'Enter') {
      event.preventDefault()
      event.stopPropagation()
      if (input.classList.contains('ce-poll__option') && input.closest('li') === this.list.lastElementChild)
        this.addOption({ id: '', text: '' }, true)
      return
    }
    // Inside a field these keys edit its text; Editor.js must not take them for moving or removing blocks.
    if ((event.key === 'Backspace' || event.key === 'Delete') && input.value !== '') event.stopPropagation()
  }
}
