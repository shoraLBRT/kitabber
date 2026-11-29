// What the editor's suggestion offers after `@` and `#` (E05-21, ADR-0148, docs/ui/editor.md): personal blogs by name
// or nickname from the search of blogs (E14-03, GET /search/blogs?kind=personal), and the tags of published posts by
// their beginning (GET /tags/suggestions). The browser asks through the site's own server (/bff/search-blogs,
// /bff/tag-suggestions).
import type { ApiClient } from './client'
import type { components } from './schema'
import { searchResultsApi } from './search'
import { mentionLabel } from '../utils/inline-html'

/** A personal blog the suggestion offers to mention. */
export interface BlogSuggestion {
  kind: 'blog'
  id: string
  /** `@` and the name, else the nickname, as the mention shows it. */
  label: string
  nickname: string | null
}

/** A tag the suggestion offers. */
export interface TagSuggestion {
  kind: 'tag'
  name: string
  /** How many published posts carry it. */
  posts: number
}

export type Suggestion = BlogSuggestion | TagSuggestion

/** The two sources; null when the answer did not come. */
export interface SuggestionsApi {
  blogs(q: string): Promise<BlogSuggestion[] | null>
  tags(q: string): Promise<TagSuggestion[] | null>
}

/** The most suggestions shown at once. */
export const suggestionLimit = 8

export type TagSuggestionView = components['schemas']['TagSuggestionView']

/** What /bff/tag-suggestions answers. */
export type TagsLookup = { status: 'found'; tags: TagSuggestionView[] } | { status: 'error' }

/** The tags by prefix, from the API (the site's server asks). */
export async function loadTagSuggestions(client: ApiClient, q: string): Promise<TagSuggestionView[] | null> {
  try {
    const { data } = await client.GET('/api/v1/tags/suggestions', { params: { query: { q } } })
    return data ?? null
  } catch {
    return null
  }
}

/** The calls as the browser makes them: through the site's own server. */
export function suggestionsApi(): SuggestionsApi {
  return {
    async blogs(q) {
      const found = await searchResultsApi().blogs(q, 'personal', 0)
      if (found.status !== 'found') return null
      return found.page.items.slice(0, suggestionLimit).map((blog) => ({
        kind: 'blog' as const,
        id: blog.id,
        label: mentionLabel(blog),
        nickname: blog.nickname ?? null,
      }))
    },
    async tags(q) {
      const found = await $fetch<TagsLookup>('/bff/tag-suggestions', { query: { q } }).catch(
        (): TagsLookup => ({ status: 'error' }),
      )
      return found.status === 'found'
        ? found.tags
            .slice(0, suggestionLimit)
            .map((tag) => ({ kind: 'tag' as const, name: tag.name, posts: tag.posts }))
        : null
    },
  }
}
