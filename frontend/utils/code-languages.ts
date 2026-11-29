// The languages of a code block (E05-15, ADR-0145): the allow list of the server (Platform.Modules.Editor
// BlockSchemas.CodeLanguages), by their highlight.js names, with the names the language picker shows. `plain` is code
// without highlighting; utils/highlight.ts registers every other one.
import { t } from '../i18n'

export const codeLanguages = [
  'plain',
  'bash',
  'c',
  'cpp',
  'csharp',
  'css',
  'go',
  'java',
  'javascript',
  'json',
  'kotlin',
  'markdown',
  'php',
  'python',
  'ruby',
  'rust',
  'sql',
  'swift',
  'typescript',
  'xml',
  'yaml',
] as const

export type CodeLanguage = (typeof codeLanguages)[number]

/** The longest code of a block, in characters (BlockSchemas.CodeMaxLength). */
export const codeMaxLength = 20_000

const names: Record<Exclude<CodeLanguage, 'plain'>, string> = {
  bash: 'Bash',
  c: 'C',
  cpp: 'C++',
  csharp: 'C#',
  css: 'CSS',
  go: 'Go',
  java: 'Java',
  javascript: 'JavaScript',
  json: 'JSON',
  kotlin: 'Kotlin',
  markdown: 'Markdown',
  php: 'PHP',
  python: 'Python',
  ruby: 'Ruby',
  rust: 'Rust',
  sql: 'SQL',
  swift: 'Swift',
  typescript: 'TypeScript',
  xml: 'HTML / XML',
  yaml: 'YAML',
}

export function isCodeLanguage(value: unknown): value is CodeLanguage {
  return typeof value === 'string' && (codeLanguages as readonly string[]).includes(value)
}

/** The name the picker and the block's label show. */
export function codeLanguageName(language: CodeLanguage): string {
  return language === 'plain' ? t('editor.codePlain') : names[language]
}
