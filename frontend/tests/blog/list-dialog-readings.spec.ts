import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, ref, type Component } from 'vue'
import SubscriptionListDialog from '../../components/blog/SubscriptionListDialog.vue'
import ReactorListDialog from '../../components/reactions/ReactorListDialog.vue'

// The dialogs behind a blog's numbers and a row of reactions (#642): a page asked for before the dialog was closed and
// opened again is dropped, and the new list goes on loading. The lists themselves: SubscriptionList.spec.ts,
// reactors.spec.ts.

interface Call {
  cursor: string | undefined
  answer: (items: string[], nextCursor: string | null) => void
}

let calls: Call[] = []
function call(index: number): Call {
  const found = calls[index]
  if (!found) throw new Error(`no call ${index}`)
  return found
}

beforeEach(() => {
  calls = []
  vi.stubGlobal(
    '$fetch',
    (_url: string, options: { query: { cursor?: string } }) =>
      new Promise((resolve) => {
        calls.push({
          cursor: options.query.cursor,
          answer: (items, nextCursor) =>
            resolve({
              status: 'found',
              page: { items: items.map((id) => ({ id, blogId: id })), nextCursor },
            }),
        })
      }),
  )
  vi.stubGlobal('useRowSubscriptions', () => ({ busy: ref(new Set<string>()), toggle: vi.fn() }))
})

afterEach(() => vi.unstubAllGlobals())

const list = defineComponent({
  name: 'ListStub',
  props: ['state', 'loadingMore', 'moreFailed', 'busy', 'kind'],
  emits: ['more', 'retry', 'toggle', 'leave'],
  template: '<i />',
})

const dialogs: [string, Component, Record<string, string>, string][] = [
  [
    'SubscriptionListDialog',
    SubscriptionListDialog,
    { blogId: 'anna', kind: 'subscribers' },
    'SubscriptionList',
  ],
  ['ReactorListDialog', ReactorListDialog, { target: 'post', id: 'p1' }, 'ReactorList'],
]

describe.each(dialogs)('%s', (_name, dialog, props, listName) => {
  function mountOpen() {
    const wrapper = mount(dialog, {
      props: { ...props, open: true },
      global: { stubs: { UiModal: { template: '<div><slot /></div>' }, [listName]: list } },
    })
    const shown = () => wrapper.findComponent(list)
    const ids = () => (shown().props('state').cards as { id: string }[]).map((card) => card.id)
    const reopen = async () => {
      await wrapper.setProps({ open: false })
      await wrapper.setProps({ open: true })
    }
    return { shown, ids, reopen }
  }

  it('drops a next page asked for before the dialog was opened again and loads the new list on', async () => {
    const { shown, ids, reopen } = mountOpen()
    call(0).answer(['a'], 'c1')
    await flushPromises()
    shown().vm.$emit('more')
    await flushPromises()
    expect(call(1).cursor).toBe('c1')
    expect(shown().props('loadingMore')).toBe(true)

    await reopen()
    expect(call(2).cursor).toBeUndefined()
    expect(shown().props('loadingMore')).toBe(false)
    call(2).answer(['x'], 'n1')
    await flushPromises()
    call(1).answer(['b'], 'c2')
    await flushPromises()
    expect(ids()).toEqual(['x'])
    expect(shown().props('loadingMore')).toBe(false)

    shown().vm.$emit('more')
    await flushPromises()
    expect(call(3).cursor).toBe('n1')
    call(3).answer(['y'], null)
    await flushPromises()
    expect(ids()).toEqual(['x', 'y'])
    expect(shown().props('state').hasMore).toBe(false)
  })

  it('drops a next page that answers before the new first page', async () => {
    const { shown, ids, reopen } = mountOpen()
    call(0).answer(['a'], 'c1')
    await flushPromises()
    shown().vm.$emit('more')
    await reopen()
    call(1).answer(['b'], 'c2')
    await flushPromises()
    expect(shown().props('state').status).toBe('loading')
    call(2).answer(['x'], 'n1')
    await flushPromises()
    expect(ids()).toEqual(['x'])
    expect(shown().props('state').hasMore).toBe(true)
  })

  it('drops a first page of the earlier opening', async () => {
    const { ids, reopen } = mountOpen()
    await reopen()
    call(1).answer(['x'], null)
    await flushPromises()
    call(0).answer(['a'], 'c1')
    await flushPromises()
    expect(ids()).toEqual(['x'])
  })
})
