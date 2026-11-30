<script setup lang="ts">
// «Журнал» (#160): the newest lines of the role journal (ADR-0168) and of the moderators' journal (ADR-0169), read-only.
// The full journal with filters is E15-13 (#177).
import { onMounted, ref } from 'vue'
import type { ApiClient } from '../api/client'
import { moderationJournal, roleAudit, type ModerationJournalLine, type RoleAuditLine } from '../api/admin'
import { spamListLine } from '../api/antispam'

const props = defineProps<{ api: ApiClient }>()

const roles = ref<RoleAuditLine[] | null>()
const moderation = ref<ModerationJournalLine[] | null>()

const time = new Intl.DateTimeFormat('ru-RU', {
  dateStyle: 'short',
  timeStyle: 'short',
  timeZone: 'Europe/Moscow',
})
const at = (value: string) => time.format(new Date(value))
const short = (id: string | null) => (id ? id.slice(0, 8) : '—')
const roleActions: Record<string, string> = { granted: 'выдана роль', revoked: 'снята роль' }

onMounted(async () => {
  const [r, m] = await Promise.all([roleAudit(props.api), moderationJournal(props.api)])
  roles.value = r
  moderation.value = m
})
</script>

<template>
  <section class="journal" aria-labelledby="journal-roles">
    <h2 id="journal-roles" class="journal__title">Роли</h2>
    <p v-if="roles === undefined" class="journal__empty">Загружаем…</p>
    <p v-else-if="roles === null" class="journal__empty" role="alert">Журнал не загрузился.</p>
    <p v-else-if="roles.length === 0" class="journal__empty">Записей пока нет.</p>
    <ul v-else class="journal__list" data-testid="role-audit">
      <li v-for="line in roles" :key="line.id" class="journal__line">
        <time :datetime="line.at">{{ at(line.at) }}</time>
        <span>
          {{ roleActions[line.action] ?? line.action }} <b>{{ line.role }}</b> аккаунту
          <code>{{ short(line.accountId) }}</code>
        </span>
      </li>
    </ul>
  </section>
  <section class="journal" aria-labelledby="journal-moderation">
    <h2 id="journal-moderation" class="journal__title">Модерация</h2>
    <p v-if="moderation === undefined" class="journal__empty">Загружаем…</p>
    <p v-else-if="moderation === null" class="journal__empty" role="alert">Журнал не загрузился.</p>
    <p v-else-if="moderation.length === 0" class="journal__empty">Записей пока нет.</p>
    <ul v-else class="journal__list" data-testid="moderation-journal">
      <li v-for="line in moderation" :key="line.id" class="journal__line">
        <time :datetime="line.at">{{ at(line.at) }}</time>
        <span v-if="spamListLine(line)">{{ spamListLine(line) }}</span>
        <span v-else>
          <template v-if="line.topicId">
            {{ line.kind }}, тема <code>{{ short(line.topicId) }}</code>
            <template v-if="line.note"> · {{ line.note }}</template>
          </template>
          <template v-else>
            {{ line.action }} · {{ line.kind }}, пост <code>{{ short(line.postId) }}</code>
          </template>
          <template v-if="line.reason"> · {{ line.reason }}</template>
        </span>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.journal + .journal {
  margin-top: var(--space-8);
}

.journal__title {
  margin: 0 0 var(--space-3);
  font-size: var(--font-size-lg);
}

.journal__empty {
  color: var(--color-muted);
}

.journal__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.journal__line {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1) var(--space-4);
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.journal__line time {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>
