<script setup lang="ts">
// The user card (#167, ADR-0174): tabs «Профиль», «Санкции», «Роли». The card carries no personal data: it is asked
// for apart, with a reason, and only by an admin (accounts.private.view), sign-in journal included (ADR-0266); the API
// journals every view. Role controls show only to roles.manage, ban controls only to the right of each kind; the API
// checks them again.
import { computed, onMounted, ref, watch } from 'vue'
import type { ApiClient } from '../api/client'
import {
  accountCard,
  assignableRoles,
  ban,
  banKinds,
  grantRole,
  personalData,
  revokeRole,
  sanctionReasons,
  setVerification,
  signInEventTitle,
  unban,
  type AccountCard,
  type BanKind,
  type PersonalData,
  type SanctionReason,
} from '../api/users'
import { roleNames, statusNames, when } from '../people'

const props = defineProps<{ api: ApiClient; accountId: string; permissions: string[] }>()
defineEmits<{ close: [] }>()

type Tab = 'profile' | 'sanctions' | 'roles'
const tabs: { id: Tab; title: string }[] = [
  { id: 'profile', title: 'Профиль' },
  { id: 'sanctions', title: 'Санкции' },
  { id: 'roles', title: 'Роли' },
]
const tab = ref<Tab>('profile')

const card = ref<AccountCard | null>()
const message = ref('')
const busy = ref(false)
const granted = computed(() => new Set(props.permissions))
const canManageRoles = computed(() => granted.value.has('roles.manage'))
const canSeePrivate = computed(() => granted.value.has('accounts.private.view'))
const banControls = computed(() => banKinds.filter((k) => granted.value.has(k.permission)))
// The mark of authenticity of the blog (#242, ADR-0259): free, put and taken by an admin, journaled with the note.
const canVerify = computed(() => granted.value.has('blogs.verify'))
const verifyNote = ref('')

const reasons = ref<SanctionReason[]>([])
const banKind = ref<BanKind>('general')
const banReason = ref('')
const banNote = ref('')
const banDays = ref<number | null>(null)

const privateReason = ref('')
const privateOpen = ref(false)
const privateData = ref<PersonalData | null>(null)

const problems: Record<string, string> = {
  last_admin: 'Это последний администратор: сначала выдайте роль другому.',
  'moderation.outranked': 'Нельзя банить аккаунт своего уровня или выше.',
  '403': 'Не хватает прав.',
}

async function load() {
  card.value = undefined
  privateData.value = null
  privateOpen.value = false
  card.value = await accountCard(props.api, props.accountId)
}

async function act(run: () => Promise<{ ok: boolean; code?: string }>, done: string) {
  busy.value = true
  const result = await run()
  busy.value = false
  message.value = result.ok ? done : (problems[result.code ?? ''] ?? 'Не получилось. Попробуйте ещё раз.')
  if (result.ok) card.value = await accountCard(props.api, props.accountId)
}

const toggleRole = (role: string, has: boolean) =>
  act(
    () => (has ? revokeRole : grantRole)(props.api, props.accountId, role),
    has ? `Роль «${roleNames[role]}» снята.` : `Роль «${roleNames[role]}» выдана.`,
  )

const putBan = () =>
  act(
    () =>
      ban(props.api, props.accountId, banKind.value, {
        reason: banReason.value,
        note: banNote.value.trim() || null,
        until: banDays.value ? new Date(Date.now() + banDays.value * 86_400_000).toISOString() : null,
      }),
    'Бан наложен.',
  )

const liftBan = (kind: BanKind) => act(() => unban(props.api, props.accountId, kind), 'Бан снят.')

async function showPrivate() {
  busy.value = true
  privateData.value = await personalData(props.api, props.accountId, privateReason.value.trim())
  busy.value = false
  message.value = privateData.value ? 'Просмотр записан в журнал.' : 'Данные не открылись.'
  if (privateData.value) privateReason.value = ''
}

async function toggleVerification(verified: boolean) {
  const profile = card.value?.profile
  if (!profile) return
  busy.value = true
  const result = await setVerification(props.api, profile.blogId, verified, verifyNote.value.trim() || null)
  busy.value = false
  if (!result.ok) {
    message.value = problems[result.code] ?? 'Не получилось. Попробуйте ещё раз.'
    return
  }
  profile.verified = result.verification.verified
  verifyNote.value = ''
  message.value = profile.verified ? 'Отметка подлинности поставлена.' : 'Отметка подлинности снята.'
}

const reasonTitle = (code: string | null) => reasons.value.find((r) => r.code === code)?.title ?? code ?? ''

onMounted(async () => {
  await load()
  if (banControls.value.length > 0) {
    reasons.value = await sanctionReasons(props.api)
    banReason.value = reasons.value[0]?.code ?? ''
    banKind.value = banControls.value[0]!.kind
  }
})
watch(
  () => props.accountId,
  () => {
    message.value = ''
    void load()
  },
)
</script>

<template>
  <article class="card" aria-labelledby="card-title" data-testid="user-card">
    <header class="card__header">
      <button type="button" class="card__back" @click="$emit('close')">← К списку</button>
      <template v-if="card">
        <h2 id="card-title" class="card__title">
          {{ card.profile?.name || card.profile?.nickname || 'Без имени' }}
        </h2>
        <p class="card__meta">
          <span v-if="card.profile?.nickname">@{{ card.profile.nickname }}</span>
          <code>{{ card.id }}</code>
        </p>
      </template>
      <h2 v-else id="card-title" class="card__title">Карточка</h2>
    </header>

    <p v-if="card === undefined" class="card__muted">Загружаем…</p>
    <p v-else-if="card === null" class="card__muted" role="alert">Карточка не загрузилась.</p>
    <template v-else>
      <div class="card__tabs" role="tablist" aria-label="Карточка пользователя">
        <button
          v-for="t in tabs"
          :id="`tab-${t.id}`"
          :key="t.id"
          type="button"
          role="tab"
          class="card__tab"
          :aria-selected="tab === t.id"
          :aria-controls="`panel-${t.id}`"
          @click="tab = t.id"
        >
          {{ t.title }}
        </button>
      </div>
      <p v-if="message" class="card__message" role="status">{{ message }}</p>

      <section
        v-if="tab === 'profile'"
        id="panel-profile"
        role="tabpanel"
        aria-labelledby="tab-profile"
        class="card__panel"
      >
        <dl class="card__facts">
          <dt>Статус</dt>
          <dd>{{ statusNames[card.status] ?? card.status }}</dd>
          <dt>Создан</dt>
          <dd>{{ when(card.createdAt) }}</dd>
          <dt>Роли</dt>
          <dd>{{ card.roles.map((r) => roleNames[r] ?? r).join(', ') || 'Пользователь' }}</dd>
        </dl>

        <template v-if="card.profile">
          <h3 class="card__subtitle">Отметка подлинности</h3>
          <p class="card__muted" data-testid="card-verification">
            {{ card.profile.verified ? 'Блог отмечен как подлинный.' : 'Отметки нет.' }}
          </p>
          <form
            v-if="canVerify"
            class="card__form"
            data-testid="verification-form"
            @submit.prevent="toggleVerification(!card.profile.verified)"
          >
            <label class="card__wide">
              Основание (запишется в журнал)
              <input v-model="verifyNote" type="text" name="verification-note" maxlength="500" />
            </label>
            <button type="submit" class="card__button" :disabled="busy">
              {{ card.profile.verified ? 'Снять отметку' : 'Поставить отметку' }}
            </button>
          </form>
        </template>

        <h3 class="card__subtitle">Баны</h3>
        <p v-if="card.bans.length === 0" class="card__muted">Банов нет.</p>
        <ul v-else class="card__list" data-testid="card-bans">
          <li v-for="b in card.bans" :key="b.id" class="card__line">
            <span>
              <b>{{ banKinds.find((k) => k.kind === b.kind)?.title ?? b.kind }}</b>
              · {{ reasonTitle(b.reason) }} · {{ b.until ? `до ${when(b.until)}` : 'навсегда' }}
            </span>
            <button
              v-if="banControls.some((k) => k.kind === b.kind)"
              type="button"
              class="card__button"
              :disabled="busy"
              @click="liftBan(b.kind as BanKind)"
            >
              Снять бан
            </button>
          </li>
        </ul>
        <form v-if="banControls.length > 0" class="card__form" @submit.prevent="putBan">
          <label>
            Бан
            <select v-model="banKind" name="kind">
              <option v-for="k in banControls" :key="k.kind" :value="k.kind">{{ k.title }}</option>
            </select>
          </label>
          <label>
            Причина
            <select v-model="banReason" name="reason">
              <option v-for="r in reasons" :key="r.code" :value="r.code">{{ r.title }}</option>
            </select>
          </label>
          <label>
            Дней (пусто — навсегда)
            <input v-model.number="banDays" type="number" min="1" name="days" />
          </label>
          <label class="card__wide">
            Слова аккаунту
            <input v-model="banNote" type="text" name="note" maxlength="500" />
          </label>
          <button type="submit" class="card__button" :disabled="busy || !banReason">Забанить</button>
        </form>

        <template v-if="canSeePrivate">
          <h3 class="card__subtitle">Персональные данные</h3>
          <button
            v-if="!privateOpen && !privateData"
            type="button"
            class="card__button"
            @click="privateOpen = true"
          >
            Показать персональные данные
          </button>
          <form
            v-else-if="!privateData"
            class="card__form"
            data-testid="private-form"
            @submit.prevent="showPrivate"
          >
            <label class="card__wide">
              Зачем они нужны (запишется в журнал)
              <textarea v-model="privateReason" name="reason" rows="2" maxlength="500" required />
            </label>
            <button type="submit" class="card__button" :disabled="busy || privateReason.trim().length < 5">
              Показать
            </button>
          </form>
          <dl v-else class="card__facts" data-testid="private-data">
            <dt>Почта</dt>
            <dd>{{ privateData.email ?? '—' }}</dd>
            <dt>Вход</dt>
            <dd>{{ privateData.signInMethods.map((m) => m.title).join(', ') || '—' }}</dd>
            <dt>Пароль</dt>
            <dd>{{ privateData.hasPassword ? 'есть' : 'нет' }}</dd>
            <dt>Устройства</dt>
            <dd>
              {{
                privateData.devices
                  .map((d) => `${d.device ?? 'неизвестно'} (${when(d.lastActiveAt)})`)
                  .join('; ') || '—'
              }}
            </dd>
            <dt>Журнал входов</dt>
            <dd>
              <span v-if="privateData.signIns.length === 0">—</span>
              <ul v-else class="card__list" data-testid="private-sign-ins">
                <li
                  v-for="(s, index) in privateData.signIns"
                  :key="`${s.at}-${index}`"
                  class="card__line"
                  :data-failed="!s.succeeded || undefined"
                >
                  <time :datetime="s.at">{{ when(s.at) }}</time>
                  <span>
                    {{ signInEventTitle(s.event, s.provider) }} · {{ s.succeeded ? 'успешно' : 'неудачно' }} ·
                    сеть {{ s.network }} · {{ s.device ?? 'неизвестно' }}
                  </span>
                </li>
              </ul>
            </dd>
          </dl>
        </template>
      </section>

      <section
        v-else-if="tab === 'sanctions'"
        id="panel-sanctions"
        role="tabpanel"
        aria-labelledby="tab-sanctions"
        class="card__panel"
      >
        <p v-if="card.sanctions.length === 0" class="card__muted">Санкций не было.</p>
        <ul v-else class="card__list" data-testid="card-sanctions">
          <li v-for="s in card.sanctions" :key="s.id" class="card__line">
            <time :datetime="s.at">{{ when(s.at) }}</time>
            <span>
              {{ s.action }} · {{ s.kind }}
              <template v-if="s.reason"> · {{ reasonTitle(s.reason) }}</template>
              <template v-if="s.note"> · «{{ s.note }}»</template>
            </span>
          </li>
        </ul>
        <p class="card__muted">Жалобы появятся в карточке вместе с их разбором (#159, #161).</p>
      </section>

      <section v-else id="panel-roles" role="tabpanel" aria-labelledby="tab-roles" class="card__panel">
        <ul v-if="canManageRoles" class="card__list" data-testid="role-controls">
          <li v-for="role in assignableRoles" :key="role" class="card__line">
            <span>{{ roleNames[role] }}</span>
            <button
              type="button"
              class="card__button"
              :disabled="busy"
              @click="toggleRole(role, card.roles.includes(role))"
            >
              {{ card.roles.includes(role) ? 'Снять роль' : 'Выдать роль' }}
            </button>
          </li>
        </ul>
        <p v-else class="card__muted">Роли назначает только администратор.</p>
        <h3 class="card__subtitle">История ролей</h3>
        <p v-if="card.roleHistory.length === 0" class="card__muted">Ролей не меняли.</p>
        <ul v-else class="card__list" data-testid="card-role-history">
          <li v-for="r in card.roleHistory" :key="r.id" class="card__line">
            <time :datetime="r.at">{{ when(r.at) }}</time>
            <span>
              {{ r.action === 'granted' ? 'выдана' : 'снята' }} роль
              <b>{{ roleNames[r.role] ?? r.role }}</b>
            </span>
          </li>
        </ul>
      </section>
    </template>
  </article>
</template>

<style scoped>
.card {
  min-width: 0;
}

.card__header {
  margin-bottom: var(--space-4);
}

.card__back {
  min-height: var(--size-touch);
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-accent);
  font: inherit;
  cursor: pointer;
}

.card__title {
  margin: var(--space-2) 0 var(--space-1);
  font-size: var(--font-size-xl);
  overflow-wrap: anywhere;
}

.card__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1) var(--space-3);
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

.card__tabs {
  display: flex;
  gap: var(--space-1);
  overflow-x: auto;
  border-bottom: var(--size-border) solid var(--color-border);
}

.card__tab {
  flex: none;
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: 0;
  border-bottom: var(--size-focus-ring) solid transparent;
  background: transparent;
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.card__tab[aria-selected='true'] {
  border-bottom-color: var(--color-accent);
  font-weight: var(--font-weight-medium);
}

.card__panel {
  padding-top: var(--space-4);
}

.card__message {
  margin: var(--space-3) 0 0;
  color: var(--color-muted);
}

.card__muted {
  color: var(--color-muted);
}

.card__subtitle {
  margin: var(--space-6) 0 var(--space-3);
  font-size: var(--font-size-lg);
}

.card__facts {
  display: grid;
  grid-template-columns: max-content minmax(0, 1fr);
  gap: var(--space-2) var(--space-4);
  margin: 0;
}

.card__facts dt {
  color: var(--color-muted);
}

.card__facts dd {
  margin: 0;
  overflow-wrap: anywhere;
}

.card__list {
  margin: 0;
  padding: 0;
  list-style: none;
}

.card__line {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-4);
  align-items: center;
  justify-content: space-between;
  padding: var(--space-3) 0;
  border-bottom: var(--size-border) solid var(--color-border);
  overflow-wrap: anywhere;
}

.card__line time {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.card__form {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-3);
  align-items: flex-end;
  margin-top: var(--space-4);
}

.card__form label {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
  font-size: var(--font-size-sm);
}

.card__form .card__wide {
  flex: 1 1 100%;
}

.card__form select,
.card__form input,
.card__form textarea {
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.card__form textarea {
  padding: var(--space-2) var(--space-3);
}

.card__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.card__button:disabled {
  cursor: default;
  opacity: 0.6;
}
</style>
