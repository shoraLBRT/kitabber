<script setup lang="ts">
// «Пользователи» (#167, ADR-0174): the search of accounts by nickname, name or id (and email, for an admin), newest
// first by pages, and the card of the chosen one. On a phone the card takes the list's place. A #users/<id> hash (a link
// from «Проверка», #537) opens that account's card.
import { onMounted, ref, watch } from 'vue'
import type { ApiClient } from '../api/client'
import { searchAccounts, type AccountItem } from '../api/users'
import { displayName, roleNames } from '../people'
import UserCard from './UserCard.vue'

const props = defineProps<{ api: ApiClient; permissions: string[]; accountId?: string | null }>()

const query = ref('')
const items = ref<AccountItem[] | null>()
const next = ref<string | null>(null)
const problem = ref('')
const selected = ref<string | null>(props.accountId ?? null)
watch(
  () => props.accountId,
  (id) => {
    if (id) selected.value = id
  },
)
const busy = ref(false)

const problems: Record<string, string> = {
  'admin.email_search_forbidden': 'Искать по почте может только администратор.',
}

async function load(more = false) {
  busy.value = true
  const page = await searchAccounts(props.api, query.value.trim(), more ? next.value : null)
  busy.value = false
  if ('error' in page) {
    problem.value = problems[page.error] ?? 'Список не загрузился.'
    if (!more) items.value = []
    return
  }
  problem.value = ''
  items.value = more ? [...(items.value ?? []), ...page.items] : page.items
  next.value = page.nextCursor ?? null
}

onMounted(() => load())
</script>

<template>
  <div class="users" :class="{ 'users--open': selected }">
    <div class="users__list">
      <form class="users__search" role="search" @submit.prevent="load()">
        <label class="users__label" for="users-query">Ник, имя, id или почта</label>
        <div class="users__row">
          <input
            id="users-query"
            v-model="query"
            class="users__input"
            type="search"
            name="q"
            autocomplete="off"
          />
          <button type="submit" class="users__button" :disabled="busy">Найти</button>
        </div>
      </form>
      <p v-if="problem" class="users__muted" role="alert">{{ problem }}</p>
      <p v-if="items === undefined" class="users__muted">Загружаем…</p>
      <p v-else-if="items && items.length === 0 && !problem" class="users__muted">Никого не нашли.</p>
      <ul v-else-if="items" class="users__items" data-testid="users-list">
        <li v-for="item in items" :key="item.id">
          <button
            type="button"
            class="users__item"
            :aria-current="item.id === selected ? 'true' : undefined"
            @click="selected = item.id"
          >
            <span class="users__name">{{ displayName(item) }}</span>
            <span class="users__tags">
              <span v-if="item.profile?.nickname">@{{ item.profile.nickname }}</span>
              <span v-for="r in item.roles" :key="r">{{ roleNames[r] ?? r }}</span>
              <span v-if="item.bans.length > 0" class="users__banned">бан</span>
            </span>
          </button>
        </li>
      </ul>
      <button v-if="next" type="button" class="users__button" :disabled="busy" @click="load(true)">
        Показать ещё
      </button>
    </div>
    <UserCard
      v-if="selected"
      class="users__card"
      :api="api"
      :account-id="selected"
      :permissions="permissions"
      @close="selected = null"
    />
  </div>
</template>

<style scoped>
.users {
  display: grid;
  grid-template-columns: minmax(0, var(--size-aside)) minmax(0, 1fr);
  gap: var(--space-6);
  align-items: start;
}

.users__search {
  margin-bottom: var(--space-4);
}

.users__label {
  display: block;
  margin-bottom: var(--space-1);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.users__row {
  display: flex;
  gap: var(--space-2);
}

.users__input {
  flex: 1;
  min-width: 0;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.users__button {
  flex: none;
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.users__muted {
  color: var(--color-muted);
}

.users__items {
  margin: 0 0 var(--space-4);
  padding: 0;
  list-style: none;
}

.users__item {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-3);
  border: 0;
  border-bottom: var(--size-border) solid var(--color-border);
  background: transparent;
  color: var(--color-text);
  font: inherit;
  text-align: left;
  cursor: pointer;
}

.users__item:hover,
.users__item[aria-current='true'] {
  background: var(--color-surface-subtle);
}

.users__name {
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}

.users__tags {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1) var(--space-3);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.users__banned {
  color: var(--color-danger);
}

@media (width < 1024px) {
  .users {
    grid-template-columns: minmax(0, 1fr);
  }

  .users--open .users__list {
    display: none;
  }
}
</style>
