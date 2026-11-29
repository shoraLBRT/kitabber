import { mount } from '@vue/test-utils'
import { describe, expect, it } from 'vitest'
import ReactionRow from '../../components/reactions/ReactionRow.vue'
import ReactorList, { type ReactorListState } from '../../components/reactions/ReactorList.vue'
import { appendReactors, type ReactorCard } from '../../api/reactions'

// The list of those who reacted (E10-04, ADR-0129): the total that opens it, the rows and the states; the dialog
// against the fake API is in e2e/reactors.spec.ts.
const stubs = { NuxtLink: { props: ['to'], template: '<a :href="to"><slot /></a>' } }

const anna: ReactorCard = {
  blogId: '0195f3a0-0000-7000-8000-0000000000c1',
  name: 'Анна',
  nickname: 'anna',
  avatarSources: [],
  kind: 'heart',
}
const boris: ReactorCard = {
  ...anna,
  blogId: '0195f3a0-0000-7000-8000-0000000000c2',
  name: null,
  nickname: 'boris',
}

const dialogStub = { name: 'ReactorListDialog', props: ['open', 'target', 'id'], template: '<i />' }

function mountList(state: ReactorListState, props: Record<string, unknown> = {}) {
  return mount(ReactorList, { props: { state, ...props }, global: { stubs } })
}

describe('ReactorList', () => {
  it('shows each person by their blog, with the reaction they put', () => {
    const list = mountList({ status: 'found', cards: [anna, boris], hasMore: false })
    const rows = list.findAll('[data-testid="reactor-card"]')
    expect(rows).toHaveLength(2)
    expect(rows[0]!.text()).toContain('Анна')
    expect(rows[0]!.find('a').attributes('href')).toBe('/u/anna')
    expect(rows[0]!.find('[data-testid="reactor-card-kind"]').attributes('data-kind')).toBe('heart')
    // A blog without a name is shown by its nickname.
    expect(rows[1]!.text()).toContain('@boris')
    expect(list.find('[data-testid="reactor-list-more"]').exists()).toBe(false)
  })

  it('asks for the next page and says when it failed', async () => {
    const list = mountList({ status: 'found', cards: [anna], hasMore: true }, { moreFailed: true })
    expect(list.find('[role="alert"]').text()).toContain('Не удалось загрузить ещё')
    await list.find('[data-testid="reactor-list-more"]').trigger('click')
    expect(list.emitted('more')).toHaveLength(1)
  })

  it('has the states «загрузка», «пусто» and «ошибка»', async () => {
    expect(mountList({ status: 'loading' }).find('[data-testid="reactor-list-loading"]').exists()).toBe(true)
    expect(mountList({ status: 'found', cards: [], hasMore: false }).text()).toContain(
      'Пока никто не оценил.',
    )
    const failed = mountList({ status: 'error' })
    expect(failed.text()).toContain('Не удалось загрузить список.')
    await failed.find('[data-testid="reactor-list-retry"]').trigger('click')
    expect(failed.emitted('retry')).toHaveLength(1)
  })
})

describe('the total of a row of reactions', () => {
  it('is shown with a target and some reactions, and opens the list', async () => {
    const row = mount(ReactionRow, {
      props: {
        reactions: [
          { kind: 'like', count: 2, mine: false },
          { kind: 'heart', count: 1, mine: true },
        ],
        reactorsOf: { target: 'post', id: anna.blogId },
      },
      global: { stubs: { ...stubs, ReactorListDialog: dialogStub } },
    })
    const total = row.find('[data-testid="like-reactors"]')
    expect(total.text()).toBe('3')
    expect(total.attributes('aria-label')).toBe('Кто оценил: 3')
    expect(row.findComponent(dialogStub).exists()).toBe(false)
    await total.trigger('click')
    const dialog = row.findComponent(dialogStub)
    expect(dialog.props('open')).toBe(true)
    expect(dialog.props('target')).toBe('post')
  })

  it('is not shown without reactions or without a target', () => {
    const none = mount(ReactionRow, {
      props: {
        reactions: [{ kind: 'like', count: 0, mine: false }],
        reactorsOf: { target: 'comment', id: 'x' },
      },
    })
    expect(none.find('[data-testid="like-reactors"]').exists()).toBe(false)
    const untargeted = mount(ReactionRow, { props: { reactions: [{ kind: 'like', count: 4, mine: false }] } })
    expect(untargeted.find('[data-testid="like-reactors"]').exists()).toBe(false)
  })
})

describe('appendReactors', () => {
  it('adds a later page without repeating a person already shown', () => {
    expect(appendReactors([anna], { items: [anna, boris], nextCursor: null }).map((c) => c.blogId)).toEqual([
      anna.blogId,
      boris.blogId,
    ])
  })
})
