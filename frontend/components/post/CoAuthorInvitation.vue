<script setup lang="ts">
// The invitation to be a co-author above the post (E07-13, FR-POST, docs/ui/post.md, ADR-0232), for the invited person
// alone: the API gives it to no one else. Accepting puts them in the header and the post in their blog; declining leaves
// no trace. A refusal stays here in words.
import { ref } from 'vue'
import UiButton from '../ui/UiButton.vue'
import { useToast } from '../../composables/useToast'
import { coAuthorApi, coAuthorProblem, withoutCoAuthor, type CoAuthorApi } from '../../api/co-author'
import type { Post } from '../../api/posts'
import { t } from '../../i18n'

const props = defineProps<{
  post: Post
  /** The author's name. */
  author: string
  /** The calls; the site's server makes them (api/co-author.ts). */
  api?: CoAuthorApi
}>()
const emit = defineEmits<{ changed: [post: Post] }>()

const toast = useToast()
const busy = ref<'accept' | 'decline' | null>(null)
const error = ref('')

async function answer(action: 'accept' | 'decline') {
  if (busy.value) return
  error.value = ''
  busy.value = action
  const api = props.api ?? coAuthorApi()
  const result = await (action === 'accept' ? api.accept(props.post.id) : api.remove(props.post.id))
  busy.value = null
  if (result.status !== 200 && result.status !== 204) {
    error.value = coAuthorProblem(result).text
    return
  }
  toast.show(t(action === 'accept' ? 'coAuthor.accepted' : 'coAuthor.declined'), { tone: 'success' })
  emit('changed', action === 'accept' ? (result.body as Post) : withoutCoAuthor(props.post))
}
</script>

<template>
  <section
    class="co-author-invitation"
    :aria-label="t('coAuthor.invitation')"
    data-testid="co-author-invitation"
  >
    <p class="co-author-invitation__text">{{ t('coAuthor.invitationText', { name: author }) }}</p>
    <p v-if="error" role="alert" class="co-author-invitation__error">{{ error }}</p>
    <div class="co-author-invitation__actions">
      <UiButton :loading="busy === 'accept'" data-testid="co-author-accept" @click="answer('accept')">{{
        t('coAuthor.accept')
      }}</UiButton>
      <UiButton
        variant="secondary"
        :loading="busy === 'decline'"
        data-testid="co-author-decline"
        @click="answer('decline')"
        >{{ t('coAuthor.decline') }}</UiButton
      >
    </div>
  </section>
</template>

<style scoped>
.co-author-invitation {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  padding: var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.co-author-invitation__text {
  margin: 0;
  overflow-wrap: anywhere;
}

.co-author-invitation__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.co-author-invitation__actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}
</style>
