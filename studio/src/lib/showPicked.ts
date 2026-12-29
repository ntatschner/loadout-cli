// A list with its own scroll can hold the entry its page shows far out of
// sight: after a reload, or from a bookmark. This brings it into view by
// moving the list alone, and only as far as it takes, so an entry that is
// already in view, such as one just pressed, never moves.

/** Scrolls the list until its picked entry is in view. Does nothing where the list has no scroll of its own, or the entry is in a closed fold. */
export function showPicked(list: HTMLElement | null | undefined): void {
  const picked = list?.querySelector<HTMLElement>('a[aria-current="page"]');

  if (!list || !picked || list.scrollHeight <= list.clientHeight) {
    return;
  }

  const overflow = getComputedStyle(list).overflowY;
  const entry = picked.getBoundingClientRect();

  if ((overflow !== 'auto' && overflow !== 'scroll') || !entry.height) {
    return;
  }

  const top = list.getBoundingClientRect().top + list.clientTop;
  const bottom = top + list.clientHeight;

  if (entry.top < top) {
    list.scrollTop += entry.top - top;
  } else if (entry.bottom > bottom) {
    list.scrollTop += entry.bottom - bottom;
  }
}
