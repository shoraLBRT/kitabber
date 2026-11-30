<script setup lang="ts">
// The panel's entry (#160, ADR-0170): sign-in through the platform's provider, the access gate by the account's rights
// and the shell. Nothing of a section loads before the gate has passed.
import { onMounted, ref, shallowRef } from 'vue'
import BrandLogo from '@/components/BrandLogo.vue'
import AppShell from '@/components/AppShell.vue'
import { createApiClient, type ApiClient } from '@/api/client'
import { createProviderApi } from '@/api/provider'
import { accountAccess } from '@/api/admin'
import { callbackPath, createSession } from '@/auth/session'
import { hasPanelAccess } from '@/access'

type Status = 'starting' | 'signed-out' | 'expired' | 'failed' | 'no-access' | 'ready'

const session = createSession({
  provider: createProviderApi(),
  storage: window.sessionStorage,
  navigate: (url) => window.location.assign(url),
  origin: window.location.origin,
})

const status = ref<Status>('starting')
const busy = ref(false)
const access = ref<{ roles: string[]; permissions: string[] }>({ roles: [], permissions: [] })

const api: ApiClient = createApiClient()
api.use({
  async onRequest({ request }) {
    const token = await session.accessToken()
    if (token) request.headers.set('Authorization', `Bearer ${token}`)
    return request
  },
  async onResponse({ response }) {
    // The token is no good any more (the session was ended elsewhere): back to the sign-in.
    if (response.status === 401) {
      session.end()
      status.value = 'expired'
    }
    return response
  },
})
const client = shallowRef(api)

async function loadAccess() {
  if (!(await session.accessToken())) {
    status.value = 'expired'
    return
  }
  const data = await accountAccess(api)
  if (!data) {
    if (status.value === 'starting') status.value = 'failed'
    return
  }
  access.value = data
  status.value = hasPanelAccess(data.permissions) ? 'ready' : 'no-access'
}

async function signIn() {
  busy.value = true
  await session.signIn()
}

async function signOut() {
  busy.value = true
  await session.signOut()
}

onMounted(async () => {
  if (window.location.pathname !== callbackPath) {
    status.value = 'signed-out'
    return
  }
  const result = await session.completeSignIn(window.location.href).catch(() => 'failed' as const)
  // The code and the state are spent: the address bar keeps no trace of them.
  window.history.replaceState(null, '', '/')
  if (result === 'signed-in') await loadAccess()
  else status.value = result === 'access-denied' ? 'no-access' : 'failed'
})
</script>

<template>
  <AppShell
    v-if="status === 'ready'"
    :api="client"
    :roles="access.roles"
    :permissions="access.permissions"
    :busy="busy"
    @sign-out="signOut"
  />
  <div v-else class="gate">
    <header class="gate__header"><BrandLogo /></header>
    <main class="gate__main">
      <p v-if="status === 'starting'" class="gate__text">Входим…</p>
      <template v-else-if="status === 'no-access'">
        <h1 class="gate__title">Нет доступа</h1>
        <p class="gate__text">
          Панель управления открыта модераторам, редакции и администраторам. У этого аккаунта нет таких прав.
        </p>
        <button type="button" class="gate__button" :disabled="busy" @click="signOut">Выйти</button>
      </template>
      <template v-else>
        <h1 class="gate__title">Панель управления</h1>
        <p v-if="status === 'expired'" class="gate__text" role="status">
          Сессия панели закончилась. Войдите снова.
        </p>
        <p v-else-if="status === 'failed'" class="gate__text" role="alert">
          Войти не получилось. Попробуйте ещё раз.
        </p>
        <p v-else class="gate__text">Войдите аккаунтом платформы.</p>
        <button type="button" class="gate__button" :disabled="busy" @click="signIn">Войти</button>
      </template>
    </main>
  </div>
</template>

<style>
/* Page base from the design tokens (brand/tokens.css, ADR-0012). */
body {
  margin: 0;
  background: var(--color-background);
  color: var(--color-text);
  font-family: var(--font-family-sans);
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
}

:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}
</style>

<style scoped>
.gate__header {
  padding: var(--space-3) var(--space-4);
}

.gate__main {
  max-width: var(--size-measure);
  margin: var(--space-12) auto 0;
  padding: 0 var(--space-4);
}

.gate__title {
  margin: 0 0 var(--space-3);
  font-size: var(--font-size-2xl);
  line-height: var(--line-height-tight);
}

.gate__text {
  margin: 0 0 var(--space-5);
  color: var(--color-muted);
}

.gate__button {
  min-height: var(--size-touch);
  padding: 0 var(--space-5);
  border: 0;
  border-radius: var(--radius-md);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font: inherit;
  font-weight: var(--font-weight-medium);
  cursor: pointer;
}

.gate__button:hover {
  background: var(--color-accent-hover);
}

.gate__button:disabled {
  cursor: progress;
  opacity: 0.7;
}
</style>
