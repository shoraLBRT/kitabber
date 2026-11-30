<script setup lang="ts">
// Freezing and deleting the account in the settings (E03-11, FR-AUTH, ADR-0180), each confirmed in a window
// (docs/ui/settings.md). Freezing hides the profile from others until «Разморозить». Deleting asks what to do with the
// posts and comments — keep them without the author or delete them — and erases the account after the waiting period;
// until then «Восстановить аккаунт» takes it back. Until the state is read the section shows a skeleton, and
// «Повторить» when it could not be. The calls come in as `api` (api/account-lifecycle.ts), so the section is tested
// without a server.
import { onMounted, ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import type {
  AccountLifecycleApi,
  AccountLifecycleState,
  ContentFate,
  LifecycleOutcome,
} from '../../api/account-lifecycle'
import { locale, t } from '../../i18n'

const props = defineProps<{ api: AccountLifecycleApi }>()

const state = ref<'loading' | 'error' | 'ready'>('loading')
const current = ref<AccountLifecycleState>({
  frozenAt: null,
  deletionRequestedAt: null,
  erasureAt: null,
  content: null,
})
const asking = ref<'freeze' | 'delete'>()
const content = ref<ContentFate>('anonymize')
const busy = ref<string>()
const formError = ref<string>()
const notice = ref<string>()

const dateFormat = new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'long', year: 'numeric' })

async function load() {
  state.value = 'loading'
  const result = await props.api.load()
  if (result.status !== 200 || !result.body) {
    state.value = 'error'
    return
  }
  current.value = result.body as AccountLifecycleState
  state.value = 'ready'
}

onMounted(load)

async function act(name: string, call: () => Promise<LifecycleOutcome>, done: string) {
  formError.value = notice.value = undefined
  busy.value = name
  const result = await call()
  busy.value = undefined
  asking.value = undefined
  if (result.status === 200 && result.body) {
    current.value = result.body as AccountLifecycleState
    notice.value = done
    return
  }
  formError.value = result.status === 401 ? t('settings.sessionEnded') : t('settings.lifecycleFailed')
}

const freeze = () => act('freeze', () => props.api.freeze(), t('settings.frozenNow'))
const unfreeze = () => act('unfreeze', () => props.api.unfreeze(), t('settings.unfrozenNow'))
const remove = () =>
  act('delete', () => props.api.requestDeletion(content.value), t('settings.deletionRequested'))
const restore = () => act('restore', () => props.api.restore(), t('settings.restoredNow'))

function date(value: string | null): string {
  return value ? dateFormat.format(new Date(value)) : ''
}
</script>

<template>
  <section class="account-lifecycle" data-testid="account-lifecycle" :aria-busy="state === 'loading'">
    <h2 class="account-lifecycle__title">{{ t('settings.lifecycle') }}</h2>

    <template v-if="state === 'loading'">
      <span class="visually-hidden" role="status">{{ t('settings.lifecycleLoading') }}</span>
      <div class="account-lifecycle__skeleton" data-testid="lifecycle-loading" />
    </template>

    <template v-else-if="state === 'error'">
      <p class="account-lifecycle__error" role="alert">{{ t('settings.lifecycleLoadFailed') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </template>

    <template v-else>
      <div
        v-if="current.deletionRequestedAt"
        class="account-lifecycle__block"
        data-testid="lifecycle-deleting"
      >
        <p class="account-lifecycle__text">
          {{ t('settings.deletionPending', { date: date(current.erasureAt) }) }}
          {{
            current.content === 'delete' ? t('settings.contentWillBeDeleted') : t('settings.contentWillStay')
          }}
        </p>
        <div class="account-lifecycle__actions">
          <UiButton :loading="busy === 'restore'" @click="restore()">{{
            t('settings.restoreAccount')
          }}</UiButton>
        </div>
      </div>

      <template v-else>
        <div class="account-lifecycle__block" data-testid="lifecycle-freeze">
          <p class="account-lifecycle__text">
            {{
              current.frozenAt
                ? t('settings.frozenSince', { date: date(current.frozenAt) })
                : t('settings.freezeHint')
            }}
          </p>
          <div class="account-lifecycle__actions">
            <UiButton v-if="current.frozenAt" :loading="busy === 'unfreeze'" @click="unfreeze()">{{
              t('settings.unfreezeAccount')
            }}</UiButton>
            <UiButton v-else variant="danger" @click="asking = 'freeze'">{{
              t('settings.freezeAccount')
            }}</UiButton>
          </div>
        </div>

        <div class="account-lifecycle__block" data-testid="lifecycle-delete">
          <p class="account-lifecycle__text">{{ t('settings.deleteHint') }}</p>
          <div class="account-lifecycle__actions">
            <UiButton variant="danger" @click="asking = 'delete'">{{ t('settings.deleteAccount') }}</UiButton>
          </div>
        </div>
      </template>

      <p v-if="formError" class="account-lifecycle__error" role="alert">{{ formError }}</p>
      <p v-if="notice" class="account-lifecycle__notice" role="status">{{ notice }}</p>
    </template>

    <UiModal
      :open="asking === 'freeze'"
      :title="t('settings.freezeConfirm')"
      @update:open="(open: boolean) => !open && (asking = undefined)"
    >
      <p class="account-lifecycle__text">{{ t('settings.freezeHint') }}</p>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="asking = undefined">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton
          variant="danger"
          :loading="busy === 'freeze'"
          data-testid="freeze-confirm"
          @click="freeze()"
          >{{ t('settings.freezeAccount') }}</UiButton
        >
      </template>
    </UiModal>

    <UiModal
      :open="asking === 'delete'"
      :title="t('settings.deleteConfirm')"
      @update:open="(open: boolean) => !open && (asking = undefined)"
    >
      <p class="account-lifecycle__text">{{ t('settings.deleteHint') }}</p>
      <fieldset class="account-lifecycle__choice">
        <legend>{{ t('settings.contentChoice') }}</legend>
        <label>
          <input v-model="content" type="radio" name="content" value="anonymize" />
          {{ t('settings.contentAnonymize') }}
        </label>
        <label>
          <input v-model="content" type="radio" name="content" value="delete" />
          {{ t('settings.contentDelete') }}
        </label>
      </fieldset>
      <template #footer>
        <UiButton variant="secondary" data-autofocus @click="asking = undefined">{{
          t('actions.cancel')
        }}</UiButton>
        <UiButton
          variant="danger"
          :loading="busy === 'delete'"
          data-testid="delete-confirm"
          @click="remove()"
          >{{ t('settings.confirmDeletion') }}</UiButton
        >
      </template>
    </UiModal>
  </section>
</template>

<style scoped>
.account-lifecycle,
.account-lifecycle__block {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.account-lifecycle__title {
  margin: 0;
  font-size: var(--font-size-lg);
}

.account-lifecycle__text {
  margin: 0;
  overflow-wrap: anywhere;
}

.account-lifecycle__choice {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  border: 0;
}

.account-lifecycle__choice legend {
  margin-bottom: var(--space-2);
  font-weight: var(--font-weight-medium);
}

.account-lifecycle__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-3);
  justify-content: flex-end;
}

.account-lifecycle__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.account-lifecycle__error {
  margin: 0;
  color: var(--color-danger);
}

.account-lifecycle__notice {
  margin: 0;
  color: var(--color-success);
}
</style>
