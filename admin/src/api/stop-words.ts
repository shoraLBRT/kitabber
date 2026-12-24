// The API calls of the stop list of topic names and addresses in «Справочники» (#544, ADR-0176): dictionaries.manage,
// an admin's. The API checks the right and every word again.
import type { ApiClient, components } from './client'
import { failure, type Change } from './topics'

export type StopWord = components['schemas']['AdminTopicStopWord']

/** The length of a word, as the API checks it. */
export const wordMinLength = 2
export const wordMaxLength = 32

/** Why the word would not be taken, or `null`; the API is the judge, this only spares a round trip. */
export function wordProblem(input: string): string | null {
  const word = input.replace(/^[^\p{L}\p{Nd}]+|[^\p{L}\p{Nd}]+$/gu, '')
  return /^[\p{L}\p{Nd}]+$/u.test(word) && word.length >= wordMinLength && word.length <= wordMaxLength
    ? null
    : `Одно слово: от ${wordMinLength} до ${wordMaxLength} букв и цифр, без пробелов и знаков.`
}

export async function stopWords(api: ApiClient): Promise<Change<StopWord[]>> {
  const { data, error, response } = await api.GET('/api/v1/admin/dictionaries/topic-stop-words')
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function addStopWord(api: ApiClient, word: string): Promise<Change<StopWord>> {
  const { data, error, response } = await api.POST('/api/v1/admin/dictionaries/topic-stop-words', {
    body: { word: word.trim() },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function removeStopWord(api: ApiClient, word: string): Promise<Change> {
  const { error, response } = await api.DELETE('/api/v1/admin/dictionaries/topic-stop-words/{word}', {
    params: { path: { word } },
  })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}
