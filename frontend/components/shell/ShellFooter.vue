<script setup lang="ts">
// The footer of the site (E15-15, ADR-0178) at the bottom of the right column: the static pages — «О проекте»,
// «Правила», «Конфиденциальность», «Правила рекомендаций» — and the product's name from brand/brand.json. On a phone
// the same links are on the «Меню» screen.
import brand from '../../../brand/brand.json'
import { staticNav } from '../../utils/navigation'
import { t } from '../../i18n'
</script>

<template>
  <footer class="shell-footer" :aria-label="t('nav.footer')" data-testid="shell-footer">
    <ul class="shell-footer__links">
      <li v-for="item in staticNav" :key="item.id">
        <NuxtLink :to="item.to" class="shell-footer__link" :data-footer="item.id">{{ item.label }}</NuxtLink>
      </li>
    </ul>
    <p class="shell-footer__brand">© {{ brand.name }}</p>
  </footer>
</template>

<style scoped>
.shell-footer {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: 0 var(--space-3);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.shell-footer__links {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2) var(--space-4);
  margin: 0;
  padding: 0;
  list-style: none;
}

.shell-footer__link {
  color: var(--color-muted);
  text-decoration: none;
}

.shell-footer__link:hover,
.shell-footer__link.router-link-active {
  color: var(--color-text);
}

.shell-footer__brand {
  margin: 0;
}
</style>
