<script setup lang="ts">
// The mark of authenticity beside a blog's name (E16-09, ADR-0259): the administration puts it for free on the personal
// blog of a person or an organisation whose authenticity it checked. Only an icon, with its meaning in words for screen
// readers and on hover; it changes nothing else about the blog.
import { BadgeCheck } from 'lucide-vue-next'
import { t } from '../../i18n'

/** `md` beside the name in a blog's header; `sm` everywhere else. */
withDefaults(defineProps<{ size?: 'sm' | 'md' }>(), { size: 'sm' })
</script>

<template>
  <span
    :class="['verified-mark', `verified-mark--${size}`]"
    role="img"
    :aria-label="t('blog.verified')"
    :title="t('blog.verified')"
    data-testid="verified-mark"
    ><BadgeCheck class="verified-mark__icon" aria-hidden="true"
  /></span>
</template>

<style scoped>
.verified-mark {
  display: inline-flex;
  align-items: center;
  flex: none;
  color: var(--color-accent);
}

.verified-mark__icon {
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
}

.verified-mark--md .verified-mark__icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}
</style>
