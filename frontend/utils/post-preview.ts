// The preview of a post (E05-23, ADR-0149): the post page's own components draw the author's draft, but nothing in it
// acts on the post. The preview page provides this key; a block that would act (a poll's vote) reads it and holds back.
import type { InjectionKey } from 'vue'

/** True inside the preview of a post: polls are not votable, the post's actions and comments are not shown. */
export const postPreviewKey: InjectionKey<boolean> = Symbol('post-preview')

/** The address of the preview page of the author's draft; the editor frames it (components/editor/PostPreview.vue). */
export const postPreviewPath = (draftId: string): string => `/write/preview/${draftId}`
