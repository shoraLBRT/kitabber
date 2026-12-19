import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import NicknameForm from '../../components/settings/NicknameForm.vue'
import { useToast } from '../../composables/useToast'
import type { NicknameCheck, NicknameSave, Profile } from '../../api/profiles'

// The nickname of the own blog (E04-05, ADR-0090): the shape checked as the person types, the API's refusals under
// the field, and the lock for 30 days after a change. e2e/nickname.spec.ts checks the flow in a browser.
const anna: Profile = {
  id: '0195f3a0-0000-7000-8000-0000000000b1',
  type: 'personal',
  name: 'Анна',
  nickname: 'anna',
  description: null,
  registeredAt: '2026-03-14T10:00:00Z',
  avatarId: null,
  avatarUrl: null,
  avatarSources: [],
  verified: false,
  subscriberCount: 0,
  subscribed: false,
  blocked: false,
  onboardingPending: false,
  notifyNewPosts: false,
  hidden: false,
  noIndex: false,
  cover: null,
  nicknameChangeableFrom: null,
}

const now = () => new Date('2026-11-26T12:00:00Z')
const toast = useToast()
afterEach(() => {
  toast.clear()
  vi.useRealTimers()
})

type Check = (nickname: string) => Promise<NicknameCheck>
const free: Check = async () => ({ status: 'free' })

function mountForm(
  save: (nickname: string) => Promise<NicknameSave>,
  profile: Profile = anna,
  check: Check = free,
) {
  return mount(NicknameForm, { props: { profile, save, check, now } })
}

describe('NicknameForm', () => {
  it('saves a new nickname without @ and in lower case', async () => {
    const save = vi.fn(async (nickname: string): Promise<NicknameSave> => ({
      status: 'saved',
      profile: { ...anna, nickname, nicknameChangeableFrom: '2026-12-26T12:00:00Z' },
    }))
    const form = mountForm(save)

    await form.find('input').setValue('@Anna_K')
    await form.find('form').trigger('submit')
    await flushPromises()

    expect(save).toHaveBeenCalledWith('anna_k')
    expect(form.emitted('saved')?.[0]?.[0]).toMatchObject({ nickname: 'anna_k' })
    expect(toast.toasts.at(-1)?.message).toBe('Никнейм изменён')
  })

  it('checks the shape before sending', async () => {
    const save = vi.fn()
    const form = mountForm(save)

    await form.find('input').setValue('1abc')
    await form.find('form').trigger('submit')

    expect(save).not.toHaveBeenCalled()
    expect(form.text()).toContain('Никнейм — от 3 до 32 латинских букв')
  })

  it('shows a taken or reserved nickname under the field', async () => {
    const form = mountForm(async () => ({
      status: 'invalid',
      errors: { nickname: 'Этот никнейм уже занят блогом или темой.' },
    }))

    await form.find('input').setValue('taken')
    await form.find('form').trigger('submit')
    await flushPromises()

    expect(form.text()).toContain('Этот никнейм уже занят блогом или темой.')
  })

  it('is locked while the 30 days run and says until when', () => {
    const form = mountForm(vi.fn(), { ...anna, nicknameChangeableFrom: '2026-12-20T12:00:00Z' })

    expect(form.find('input').attributes('disabled')).toBeDefined()
    expect(form.find('[data-testid="nickname-locked"]').text()).toContain('20 декабря 2026')
  })

  it('locks itself when the API says it is too soon', async () => {
    const form = mountForm(async () => ({
      status: 'too-soon',
      message: 'Никнейм можно менять раз в 30 дней.',
    }))

    await form.find('input').setValue('anna_new')
    await form.find('form').trigger('submit')
    await flushPromises()

    expect(form.find('[data-testid="nickname-locked"]').text()).toBe('Никнейм можно менять раз в 30 дней.')
  })

  it('keeps what was typed when the save fails', async () => {
    const form = mountForm(async () => ({ status: 'error' }))

    await form.find('input').setValue('anna_new')
    await form.find('form').trigger('submit')
    await flushPromises()

    expect((form.find('input').element as HTMLInputElement).value).toBe('anna_new')
    expect(toast.toasts.at(-1)?.message).toBe('Не удалось сохранить. Попробуйте ещё раз.')
  })
})

// Whether the nickname is free, asked as the person types (#415).
describe('NicknameForm while typing', () => {
  const checkText = (form: ReturnType<typeof mountForm>) => form.find('[data-testid="nickname-check"]').text()

  it('asks once the typing pauses and says the nickname is free', async () => {
    vi.useFakeTimers()
    const check = vi.fn(free)
    const form = mountForm(vi.fn(), anna, check)

    await form.find('input').setValue('ann')
    await vi.advanceTimersByTimeAsync(399)
    await form.find('input').setValue('@Ann_K')
    await vi.advanceTimersByTimeAsync(399)
    expect(check).not.toHaveBeenCalled()
    expect(checkText(form)).toBe('Проверяем…')

    await vi.advanceTimersByTimeAsync(1)
    expect(check.mock.calls).toEqual([['ann_k']])
    expect(checkText(form)).toBe('✓ свободен')
  })

  it('shows a taken nickname under the field without a save', async () => {
    vi.useFakeTimers()
    const save = vi.fn()
    const form = mountForm(save, anna, async () => ({
      status: 'refused',
      message: 'Этот никнейм уже занят блогом или темой.',
    }))

    await form.find('input').setValue('boris')
    await vi.advanceTimersByTimeAsync(400)

    expect(form.find('.ui-field__error').text()).toBe('Этот никнейм уже занят блогом или темой.')
    expect(checkText(form)).toBe('')
    expect(save).not.toHaveBeenCalled()
  })

  it('drops an answer about a nickname typed earlier', async () => {
    vi.useFakeTimers()
    const answers = new Map<string, (result: NicknameCheck) => void>()
    const form = mountForm(vi.fn(), anna, (nickname) => new Promise((done) => answers.set(nickname, done)))

    await form.find('input').setValue('boris')
    await vi.advanceTimersByTimeAsync(400)
    await form.find('input').setValue('boris_k')
    await vi.advanceTimersByTimeAsync(400)
    answers.get('boris_k')!({ status: 'free' })
    await flushPromises()
    answers.get('boris')!({ status: 'refused', message: 'Занят.' })
    await flushPromises()

    expect(checkText(form)).toBe('✓ свободен')
    expect(form.find('.ui-field__error').exists()).toBe(false)
  })

  it('does not ask about a malformed nickname or the own one', async () => {
    vi.useFakeTimers()
    const check = vi.fn(free)
    const form = mountForm(vi.fn(), anna, check)

    await form.find('input').setValue('1abc')
    await vi.advanceTimersByTimeAsync(400)
    await form.find('input').setValue('@ANNA')
    await vi.advanceTimersByTimeAsync(400)

    expect(check).not.toHaveBeenCalled()
    expect(checkText(form)).toBe('')
  })

  it('says when the check failed and still lets the person save', async () => {
    vi.useFakeTimers()
    const save = vi.fn(async (): Promise<NicknameSave> => ({ status: 'error' }))
    const form = mountForm(save, anna, async () => ({ status: 'error' }))

    await form.find('input').setValue('anna_new')
    await vi.advanceTimersByTimeAsync(400)
    expect(checkText(form)).toContain('Не удалось проверить')

    await form.find('form').trigger('submit')
    expect(save).toHaveBeenCalledWith('anna_new')
  })

  it('keeps the refusal of the save when an earlier check answers after it', async () => {
    vi.useFakeTimers()
    let answer!: (result: NicknameCheck) => void
    const form = mountForm(
      async () => ({ status: 'invalid', errors: { nickname: 'Занят.' } }),
      anna,
      () => new Promise((done) => (answer = done)),
    )

    await form.find('input').setValue('boris')
    await vi.advanceTimersByTimeAsync(400)
    await form.find('form').trigger('submit')
    await flushPromises()
    answer({ status: 'free' })
    await flushPromises()

    expect(form.find('.ui-field__error').text()).toBe('Занят.')
    expect(checkText(form)).toBe('')
  })
})
