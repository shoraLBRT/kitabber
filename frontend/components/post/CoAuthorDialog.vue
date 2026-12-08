<script setup lang="ts">
// «Соавтор» of the post's «…» menu (E07-13, FR-POST, docs/ui/post.md, ADR-0232). For the author: the form that invites a
// person by nickname, the invitation that waits (withdraw it), or the co-author (remove them). For the co-author: leaving.
// Each change closes the dialog with a toast and passes the post up as it now is; a refusal stays here in words.
import { computed, nextTick, ref, watch } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiField from '../ui/UiField.vue'
import UiModal from '../ui/UiModal.vue'
import { useToast } from '../../composables/useToast'
import {
  coAuthorApi,
  coAuthorProblem,
  nicknameOf,
  personName,
  withoutCoAuthor,
  type CoAuthorApi,
} from '../../api/co-author'
import type { Post } from '../../api/posts'
import { t } from '../../i18n'

const props = defineProps<{
  post: Post
  /** The reader wrote the post; otherwise they are its co-author. */
  own: boolean
  /** The calls; the site's server makes them (api/co-author.ts). */
  api?: CoAuthorApi
}>()

const open = defineModel<boolean>('open', { default: false })
const emit = defineEmits<{ changed: [post: Post] }>()

const toast = useToast()
const nickname = ref('')
const fieldError = ref<string>()
const error = ref('')
const busy = ref(false)

const mode = computed(() => {
  if (!props.own) return 'leave'
  if (props.post.coAuthorAccountId) return 'remove'
  return props.post.coAuthorInvitation ? 'withdraw' : 'invite'
})
const name = computed(() =>
  personName(mode.value === 'withdraw' ? props.post.coAuthorInvitation?.person : props.post.coAuthor),
)
const texts = computed(() => {
  switch (mode.value) {
    case 'leave':
      return { text: t('coAuthor.leaveText'), confirm: t('coAuthor.leave'), done: t('coAuthor.left') }
    case 'remove':
      return {
        text: t('coAuthor.current', { name: name.value }),
        confirm: t('coAuthor.remove'),
        done: t('coAuthor.removed'),
      }
    case 'withdraw':
      return {
        text: t('coAuthor.waiting', { name: name.value }),
        confirm: t('coAuthor.withdraw'),
        done: t('coAuthor.withdrawn'),
      }
    default:
      return { text: t('coAuthor.inviteText'), confirm: t('coAuthor.invite'), done: t('coAuthor.invited') }
  }
})

watch(open, (isOpen) => {
  if (!isOpen) return
  nickname.value = ''
  fieldError.value = undefined
  error.value = ''
})

async function submit() {
  if (busy.value) return
  fieldError.value = undefined
  error.value = ''
  const inviting = mode.value === 'invite'
  if (inviting && !nicknameOf(nickname.value)) {
    fieldError.value = t('coAuthor.nicknameMissing')
    return
  }
  const api = props.api ?? coAuthorApi()
  const { done } = texts.value
  busy.value = true
  const result = await (inviting
    ? api.invite(props.post.id, nicknameOf(nickname.value))
    : api.remove(props.post.id))
  busy.value = false
  if (result.status === 200 || result.status === 204) {
    open.value = false
    // The focus goes back to the menu first: the dialog leaves the page with the co-authorship.
    await nextTick()
    toast.show(done, { tone: 'success' })
    emit('changed', inviting ? (result.body as Post) : withoutCoAuthor(props.post))
    return
  }
  const problem = coAuthorProblem(result)
  if (inviting && problem.field) fieldError.value = problem.text
  else error.value = problem.text
}
</script>

<template>
  <UiModal v-model:open="open" :title="t('coAuthor.title')">
    <form id="co-author-form" class="co-author" data-testid="co-author-dialog" @submit.prevent="submit">
      <p class="co-author__text">{{ texts.text }}</p>
      <UiField
        v-if="mode === 'invite'"
        v-model="nickname"
        :label="t('coAuthor.nickname')"
        :hint="t('coAuthor.nicknameHint')"
        :error="fieldError"
        autocomplete="off"
        autocapitalize="none"
        spellcheck="false"
        maxlength="64"
        data-autofocus
        data-testid="co-author-nickname"
      />
      <p v-if="error" role="alert" class="co-author__error" data-testid="co-author-error">{{ error }}</p>
    </form>
    <template #footer>
      <UiButton variant="secondary" @click="open = false">{{ t('actions.cancel') }}</UiButton>
      <UiButton
        type="submit"
        form="co-author-form"
        :variant="mode === 'invite' ? 'primary' : 'danger'"
        :loading="busy"
        data-testid="co-author-confirm"
        >{{ texts.confirm }}</UiButton
      >
    </template>
  </UiModal>
</template>

<style scoped>
.co-author {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.co-author__text {
  margin: 0;
  overflow-wrap: anywhere;
}

.co-author__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}
</style>
