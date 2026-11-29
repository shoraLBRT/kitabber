// The grid of a gallery (E05-12, ADR-0133), the same in the editor and on the post page: the pictures go in rows of
// one to three, by count. One picture takes the row; two share it; three are one wide over two; four are two rows of
// two; from five on, rows of three, with a row of two first when two are left over and the last three split into two
// rows of two when one is left over, so no row holds a single picture after the first.

/** The most pictures one gallery holds (Platform.Modules.Editor BlockSchemas.GalleryMaxItems). */
export const galleryMaxItems = 10

/** How many pictures each row of a gallery of `count` holds, top to bottom; they add up to `count`. */
export function galleryRows(count: number): number[] {
  const n = Math.max(0, Math.floor(count))
  if (n <= 2) return n === 0 ? [] : [n]
  if (n === 3) return [1, 2]
  if (n === 4) return [2, 2]
  const rest = n % 3
  const threes = Array<number>(Math.floor(n / 3)).fill(3)
  if (rest === 2) return [2, ...threes]
  if (rest === 1) return [...threes.slice(0, -1), 2, 2]
  return threes
}

/** The pictures split into the rows of galleryRows, in order. */
export function galleryGrid<T>(items: readonly T[]): T[][] {
  let start = 0
  return galleryRows(items.length).map((size) => items.slice(start, (start += size)))
}
