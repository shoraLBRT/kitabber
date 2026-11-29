// What changed between two versions of a post (E07-09, ADR-0156), from the plain text of their blocks that the server
// gives. Blocks are matched by their id (the editor keeps a block's id while it is edited), in order: a block only in
// the newer version is added, one only in the older is removed, one in both with another text is changed and its words
// are compared. The longest common subsequence does both; a pair too long to compare word by word is shown as the old
// text removed and the new one added.

/** The plain text of one block, as the API gives it. */
export interface DiffBlock {
  id: string
  type: string
  text: string
}

/** A run of words that both texts have, only the newer one has, or only the older one had. */
export interface WordPart {
  text: string
  kind: 'same' | 'added' | 'removed'
}

export type BlockChange =
  | { kind: 'same'; type: string; text: string }
  | { kind: 'added' | 'removed'; type: string; text: string }
  | { kind: 'changed'; type: string; parts: WordPart[] }

/** Above this many cells, a pair of texts is not compared word by word. */
const maxCells = 1_000_000

// The pairs of indexes the two sequences share, in order: the longest common subsequence by `same`.
function common<T>(a: readonly T[], b: readonly T[], same: (x: T, y: T) => boolean): [number, number][] {
  const n = a.length
  const m = b.length
  const lengths = Array.from({ length: n + 1 }, () => new Uint32Array(m + 1))
  for (let i = n - 1; i >= 0; i--)
    for (let j = m - 1; j >= 0; j--)
      lengths[i]![j] = same(a[i]!, b[j]!)
        ? lengths[i + 1]![j + 1]! + 1
        : Math.max(lengths[i + 1]![j]!, lengths[i]![j + 1]!)
  const pairs: [number, number][] = []
  let i = 0
  let j = 0
  while (i < n && j < m) {
    if (same(a[i]!, b[j]!)) {
      pairs.push([i++, j++])
    } else if (lengths[i + 1]![j]! >= lengths[i]![j + 1]!) i++
    else j++
  }
  return pairs
}

function push(parts: WordPart[], text: string, kind: WordPart['kind']) {
  if (text === '') return
  const last = parts.at(-1)
  if (last?.kind === kind) last.text += text
  else parts.push({ text, kind })
}

/** The words of `before` and `after`, each run marked as kept, added or removed; spaces go with the words. */
export function diffWords(before: string, after: string): WordPart[] {
  const a = before.split(/(\s+)/).filter((token) => token !== '')
  const b = after.split(/(\s+)/).filter((token) => token !== '')
  const parts: WordPart[] = []
  if (a.length * b.length > maxCells) {
    push(parts, before, 'removed')
    push(parts, after, 'added')
    return parts
  }
  let i = 0
  let j = 0
  for (const [x, y] of [...common(a, b, (p, q) => p === q), [a.length, b.length] as [number, number]]) {
    push(parts, a.slice(i, x).join(''), 'removed')
    push(parts, b.slice(j, y).join(''), 'added')
    if (x < a.length) push(parts, a[x]!, 'same')
    i = x + 1
    j = y + 1
  }
  return parts
}

/** The blocks of the newer version against the older one, in reading order; an older block removed stands where it was. */
export function diffBlocks(before: readonly DiffBlock[], after: readonly DiffBlock[]): BlockChange[] {
  const changes: BlockChange[] = []
  let i = 0
  let j = 0
  const pairs = common(before, after, (x, y) => x.id !== '' && x.id === y.id)
  for (const [x, y] of [...pairs, [before.length, after.length] as [number, number]]) {
    for (const block of before.slice(i, x))
      changes.push({ kind: 'removed', type: block.type, text: block.text })
    for (const block of after.slice(j, y)) changes.push({ kind: 'added', type: block.type, text: block.text })
    if (x < before.length) {
      const old = before[x]!
      const now = after[y]!
      changes.push(
        old.text === now.text
          ? { kind: 'same', type: now.type, text: now.text }
          : { kind: 'changed', type: now.type, parts: diffWords(old.text, now.text) },
      )
    }
    i = x + 1
    j = y + 1
  }
  return changes
}

/** Whether anything but the kept blocks is in the changes. */
export function hasChanges(changes: readonly BlockChange[]): boolean {
  return changes.some((change) => change.kind !== 'same')
}
