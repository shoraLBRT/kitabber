<script setup lang="ts">
// Layout of the preview of a post (E05-23, ADR-0149): the editor frames this page at the width of a computer or of a
// phone, so it holds only the column of the post page, with the shell's gaps around it at each width. Links lead
// nowhere here: a click on one would take the frame away from the preview, so the preview holds it back.
function holdLinks(event: MouseEvent) {
  if (event.target instanceof Element && event.target.closest('a[href]')) event.preventDefault()
}
</script>

<template>
  <main class="preview-layout" data-testid="preview-layout" @click.capture="holdLinks">
    <slot />
  </main>
</template>

<style scoped>
.preview-layout {
  box-sizing: border-box;
  max-width: calc(var(--size-feed) + 2 * var(--space-6));
  margin: 0 auto;
  padding: var(--space-6);
}

@media (max-width: 924px) {
  .preview-layout {
    padding: var(--space-4);
  }
}
</style>
