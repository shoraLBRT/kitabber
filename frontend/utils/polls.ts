// The limits and the shape of a poll block (E05-16, ADR-0146), the same as the server's (BlockSchemas in the Editor
// module): 2 to 10 options, a question of at most 300 characters and options of at most 100, all plain text. The
// ids are the server's: '' until the post is saved, then the ones it gave.

export const pollMinOptions = 2
export const pollMaxOptions = 10
export const pollQuestionMaxLength = 300
export const pollOptionMaxLength = 100

export interface PollOptionData {
  id: string
  text: string
}

export interface PollData {
  poll: string
  question: string
  options: PollOptionData[]
  anonymous: boolean
  multiple: boolean
}

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** An id the server gave, or '' for none: anything else is not one. */
export function pollId(value: unknown): string {
  return typeof value === 'string' && uuid.test(value) ? value.toLowerCase() : ''
}

/** A line of plain text as the server keeps it: runs of white space as single spaces, trimmed, at most `max` long. */
export function pollText(value: unknown, max: number): string {
  if (typeof value !== 'string') return ''
  return value
    .replace(/[\s\p{Cc}]+/gu, ' ')
    .trim()
    .slice(0, max)
    .trim()
}

/**
 * The poll as the document holds it, or `null` for an unfinished one: without a question or with fewer than two
 * options. Blank options are dropped, and so is an option that reads like an earlier one (case aside); an id seen
 * twice is kept only on the first option.
 */
export function pollData(data: Record<string, unknown>): PollData | null {
  const question = pollText(data.question, pollQuestionMaxLength)
  const texts = new Set<string>()
  const ids = new Set<string>()
  const options: PollOptionData[] = []
  for (const item of Array.isArray(data.options) ? data.options : []) {
    const option = (item ?? {}) as Record<string, unknown>
    const text = pollText(option.text, pollOptionMaxLength)
    const key = text.toLocaleLowerCase('ru')
    if (text === '' || texts.has(key) || options.length === pollMaxOptions) continue
    texts.add(key)
    let id = pollId(option.id)
    if (ids.has(id)) id = ''
    if (id !== '') ids.add(id)
    options.push({ id, text })
  }
  if (question === '' || options.length < pollMinOptions) return null
  return {
    poll: pollId(data.poll),
    question,
    options,
    anonymous: data.anonymous === true,
    multiple: data.multiple === true,
  }
}
