<script setup lang="ts">
// The dialog behind the counter of a row of reactions (E10-04, FR-REACT, docs/ui/post.md, ADR-0129): «Оценили» of a
// post or a comment in a modal (a bottom sheet on a phone). The first page is read when the dialog opens and «Показать
// ещё» reads the next, through server/routes/bff/reactors.get.ts.
import { computed, ref, watch } from 'vue'
import UiModal from '../ui/UiModal.vue'
import ReactorList, { type ReactorListState } from './ReactorList.vue'
import {
  appendReactors,
  type ReactionTarget,
  type ReactorCard,
  type ReactorListLookup,
} from '../../api/reactions'
import { t } from '../../i18n'

const props = defineProps<{ target: ReactionTarget; id: string }>()
const open = defineModel<boolean>('open', { default: false })

const status = ref<'loading' | 'error' | 'found'>('loading')
const cards = ref<ReactorCard[]>([])
const nextCursor = ref<string | null>(null)
const loadingMore = ref(false)
const moreFailed = ref(false)

const state = computed<ReactorListState>(() =>
  status.value === 'found'
    ? { status: 'found', cards: cards.value, hasMore: nextCursor.value !== null }
    : { status: status.value },
)

function read(cursor: string | null): Promise<ReactorListLookup> {
  return $fetch<ReactorListLookup>('/bff/reactors', {
    query: { target: props.target, id: props.id, ...(cursor ? { cursor } : {}) },
  }).catch((): ReactorListLookup => ({ status: 'error' }))
}

// Every opening starts a new reading: a page an older one still brings is dropped, so a next page asked for before the
// dialog was closed and opened again does not join the new list (#642).
let reading = 0
async function loadFirst() {
  const current = ++reading
  status.value = 'loading'
  loadingMore.value = false
  moreFailed.value = false
  const lookup = await read(null)
  if (current !== reading) return
  if (lookup.status !== 'found') {
    status.value = 'error'
    return
  }
  cards.value = lookup.page.items
  nextCursor.value = lookup.page.nextCursor ?? null
  status.value = 'found'
}

async function loadMore() {
  if (loadingMore.value || !nextCursor.value) return
  const current = reading
  loadingMore.value = true
  const lookup = await read(nextCursor.value)
  if (current !== reading) return
  loadingMore.value = false
  if (lookup.status !== 'found') {
    moreFailed.value = true
    return
  }
  moreFailed.value = false
  cards.value = appendReactors(cards.value, lookup.page)
  nextCursor.value = lookup.page.nextCursor ?? null
}

watch(
  open,
  (shown) => {
    if (shown) void loadFirst()
  },
  { immediate: true },
)
</script>

<template>
  <UiModal v-model:open="open" :title="t('reactors.title')">
    <ReactorList
      :state="state"
      :loading-more="loadingMore"
      :more-failed="moreFailed"
      @retry="loadFirst()"
      @more="loadMore()"
      @leave="open = false"
    />
  </UiModal>
</template>
