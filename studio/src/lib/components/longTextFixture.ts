// Stands in for the layout jsdom does not have: text wraps at a number of
// characters a line, each line 20px, and clamped text is two lines at most.
import { tick } from 'svelte';

const LINE = 20;

export interface Lines {
  /** Sets how many characters fit on a line, and tells whoever watches sizes. */
  width: (characters: number) => Promise<void>;
  restore: () => void;
}

export function stubLines(start = 40): Lines {
  let characters = start;
  const watchers = new Set<() => void>();
  const proto = HTMLElement.prototype;
  const kept = { scrollHeight: Object.getOwnPropertyDescriptor(proto, 'scrollHeight'), clientHeight: Object.getOwnPropertyDescriptor(proto, 'clientHeight') };
  const observer = globalThis.ResizeObserver;
  const sheet = document.createElement('style');

  const whole = (one: HTMLElement) => (one.classList.contains('ls-long-text') ? Math.ceil((one.textContent ?? '').length / characters) * LINE : 0);

  Object.defineProperty(proto, 'scrollHeight', { configurable: true, get(this: HTMLElement) { return whole(this); } });
  Object.defineProperty(proto, 'clientHeight', { configurable: true, get(this: HTMLElement) { return this.classList.contains('clamped') ? Math.min(whole(this), 2 * LINE) : whole(this); } });

  sheet.textContent = `.ls-long-text { line-height: ${LINE}px; }`;
  document.head.append(sheet);

  globalThis.ResizeObserver = class {
    #heard: () => void;
    constructor(heard: () => void) { this.#heard = heard; }
    observe() { watchers.add(this.#heard); }
    unobserve() {}
    disconnect() { watchers.delete(this.#heard); }
  } as unknown as typeof ResizeObserver;

  return {
    async width(next) {
      characters = next;
      watchers.forEach((heard) => heard());
      await tick();
    },
    restore() {
      for (const name of ['scrollHeight', 'clientHeight'] as const) {
        const was = kept[name];

        if (was) {
          Object.defineProperty(proto, name, was);
        } else {
          delete (proto as unknown as Record<string, unknown>)[name];
        }
      }

      globalThis.ResizeObserver = observer;
      sheet.remove();
    },
  };
}
