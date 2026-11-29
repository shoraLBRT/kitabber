import type { API, BlockAPI } from '@editorjs/editorjs'
import { describe, expect, it, vi } from 'vitest'
import { isEmptyDocument, toEditorData, toPostDocument } from '../../editor/document'
import { PollTool } from '../../editor/poll'
import type { PollData } from '../../utils/polls'
import { pollData, pollMaxOptions } from '../../utils/polls'
import { viewBlocks } from '../../utils/post-blocks'

// E05-16, ADR-0146: the «Опрос» block in the editor — a question, 2 to 10 options and two settings, the server's ids
// carried over — and in the document, where an unfinished poll is left out.

const pollUuid = '0195f3a0-0000-7000-8000-0000000000a1'
const optionA = '0195f3a0-0000-7000-8000-0000000000a2'
const optionB = '0195f3a0-0000-7000-8000-0000000000a3'

function tool(data: Partial<PollData> = {}, readOnly = false) {
  const dispatchChange = vi.fn()
  const instance = new PollTool({
    data,
    api: {} as API,
    block: { id: 'p1', dispatchChange } as unknown as BlockAPI,
    readOnly,
    config: {},
  })
  const element = instance.render()
  document.body.append(element)
  const options = () => [...element.querySelectorAll<HTMLInputElement>('[data-testid="poll-option"]')]
  const question = element.querySelector<HTMLInputElement>('[data-testid="poll-question"]')!
  const add = element.querySelector<HTMLButtonElement>('[data-testid="poll-add-option"]')!
  const removes = () => [...element.querySelectorAll<HTMLButtonElement>('[data-testid="poll-remove-option"]')]
  return { instance, element, options, question, add, removes, dispatchChange }
}

function type(input: HTMLInputElement, value: string) {
  input.value = value
  input.dispatchEvent(new Event('input'))
}

describe('PollTool: the editor block', () => {
  it('starts with a question and two empty options, both settings off', () => {
    const { instance, options, question, removes } = tool()

    expect(question.placeholder).toBe('Вопрос')
    expect(options().map((o) => o.placeholder)).toEqual(['Вариант 1', 'Вариант 2'])
    expect(removes().every((b) => b.disabled)).toBe(true)
    expect(instance.save()).toEqual({
      poll: '',
      question: '',
      options: [
        { id: '', text: '' },
        { id: '', text: '' },
      ],
      anonymous: false,
      multiple: false,
    })
  })

  it('adds options up to ten, by the button and by Enter in the last one, and takes them out down to two', () => {
    const { options, add, removes, dispatchChange } = tool()

    add.click()
    expect(options()).toHaveLength(3)
    expect(document.activeElement).toBe(options()[2])
    options()[2]!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }))
    expect(options()).toHaveLength(4)
    while (!add.disabled) add.click()
    expect(options()).toHaveLength(pollMaxOptions)

    removes()[0]!.click()
    expect(options()).toHaveLength(pollMaxOptions - 1)
    expect(options()[0]!.placeholder).toBe('Вариант 1')
    expect(add.disabled).toBe(false)
    expect(dispatchChange).toHaveBeenCalled()
  })

  it('keeps the ids the server gave, the settings and the typed text', () => {
    const { instance, options, question, element } = tool({
      poll: pollUuid,
      question: 'Чай или кофе?',
      options: [
        { id: optionA, text: 'Чай' },
        { id: optionB, text: 'Кофе' },
      ],
      anonymous: true,
      multiple: true,
    })
    type(question, 'Чай, кофе или <b>какао</b>?')
    type(options()[1]!, 'Кофе с молоком')

    expect(instance.save()).toEqual({
      poll: pollUuid,
      question: 'Чай, кофе или <b>какао</b>?',
      options: [
        { id: optionA, text: 'Чай' },
        { id: optionB, text: 'Кофе с молоком' },
      ],
      anonymous: true,
      multiple: true,
    })
    // A saved poll warns that it cannot be changed once someone voted.
    expect(element.querySelector('.ce-poll__hint')?.textContent).toContain('нельзя изменить')
  })

  it('cannot be changed in read-only mode', () => {
    const { question, options, add } = tool({ question: '?' }, true)

    expect(question.readOnly).toBe(true)
    expect(options().every((o) => o.readOnly)).toBe(true)
    expect(add.disabled).toBe(true)
  })
})

describe('the poll block in the document', () => {
  it('goes to the server as plain text, blank and repeated options left out', () => {
    const document = toPostDocument({
      blocks: [
        {
          id: 'p1',
          type: 'poll',
          data: {
            poll: pollUuid,
            question: '  Чай   или кофе? ',
            options: [
              { id: optionA, text: ' Чай ' },
              { id: '', text: '' },
              { id: optionA, text: 'Кофе' },
              { id: 'forged', text: 'чай' },
            ],
            anonymous: true,
            multiple: 'yes',
          },
        },
      ],
    })

    expect(document.blocks).toEqual([
      {
        id: 'p1',
        type: 'poll',
        data: {
          poll: pollUuid,
          question: 'Чай или кофе?',
          options: [
            { id: optionA, text: 'Чай' },
            { id: '', text: 'Кофе' },
          ],
          anonymous: true,
          multiple: false,
        },
      },
    ])
    expect(isEmptyDocument(document)).toBe(false)
    expect(toEditorData(document).blocks[0]!.type).toBe('poll')
  })

  it('leaves out an unfinished poll, so a draft still saves', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'p1', type: 'poll', data: { question: '', options: [{ text: 'a' }, { text: 'b' }] } },
        { id: 'p2', type: 'poll', data: { question: '?', options: [{ text: 'a' }, { text: ' ' }] } },
      ],
    })

    expect(document.blocks).toEqual([])
  })

  it('keeps at most ten options', () => {
    const data = pollData({
      question: '?',
      options: Array.from({ length: 12 }, (_, i) => ({ text: `${i}` })),
    })

    expect(data?.options).toHaveLength(pollMaxOptions)
  })

  it('is read for the post page only with the ids the server gave', () => {
    const saved = {
      poll: pollUuid,
      question: '?',
      options: [
        { id: optionA, text: 'a' },
        { id: optionB, text: 'b' },
      ],
    }
    const blocks = viewBlocks({
      version: 1,
      blocks: [
        { id: 'p1', type: 'poll', data: saved },
        { id: 'p2', type: 'poll', data: { ...saved, poll: '' } },
      ],
    })

    expect(blocks.map((b) => b.kind)).toEqual(['poll', 'unknown'])
  })
})
