// The highlighter of code blocks (E05-15, ADR-0145): highlight.js core with the languages of the allow list
// (utils/code-languages.ts), bundled with the site and never taken from a CDN. Loaded only by a dynamic import when a code
// block comes on screen (components/post/CodeBlock.vue), so a page without code never downloads it. The result is
// escaped text with `<span class="hljs-…">` around the tokens: the colours are the site's classes on design tokens, no
// inline styles (ADR-0141).
import hljs from 'highlight.js/lib/core'
import bash from 'highlight.js/lib/languages/bash'
import c from 'highlight.js/lib/languages/c'
import cpp from 'highlight.js/lib/languages/cpp'
import csharp from 'highlight.js/lib/languages/csharp'
import css from 'highlight.js/lib/languages/css'
import go from 'highlight.js/lib/languages/go'
import java from 'highlight.js/lib/languages/java'
import javascript from 'highlight.js/lib/languages/javascript'
import json from 'highlight.js/lib/languages/json'
import kotlin from 'highlight.js/lib/languages/kotlin'
import markdown from 'highlight.js/lib/languages/markdown'
import php from 'highlight.js/lib/languages/php'
import python from 'highlight.js/lib/languages/python'
import ruby from 'highlight.js/lib/languages/ruby'
import rust from 'highlight.js/lib/languages/rust'
import sql from 'highlight.js/lib/languages/sql'
import swift from 'highlight.js/lib/languages/swift'
import typescript from 'highlight.js/lib/languages/typescript'
import xml from 'highlight.js/lib/languages/xml'
import yaml from 'highlight.js/lib/languages/yaml'
import type { CodeLanguage } from './code-languages'

const languages = {
  bash,
  c,
  cpp,
  csharp,
  css,
  go,
  java,
  javascript,
  json,
  kotlin,
  markdown,
  php,
  python,
  ruby,
  rust,
  sql,
  swift,
  typescript,
  xml,
  yaml,
} satisfies Record<Exclude<CodeLanguage, 'plain'>, unknown>

for (const [name, language] of Object.entries(languages)) hljs.registerLanguage(name, language)

/**
 * The code as escaped HTML with the tokens of `language` in highlight.js classes; null for `plain` or a language
 * that is not registered, which stay the plain text the page drew first.
 */
export function highlightCode(code: string, language: CodeLanguage): string | null {
  if (language === 'plain' || !hljs.getLanguage(language)) return null
  return hljs.highlight(code, { language, ignoreIllegals: true }).value
}
