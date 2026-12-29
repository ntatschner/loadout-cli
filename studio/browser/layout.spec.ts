// Nothing moves under you, and nothing you picked is carried out of view:
// lists, tiles and long entries measured in a real browser.
import { expect, test as base, type Locator, type Page } from '@playwright/test';
import { daemon, Fails, type Answers, type Daemon } from './daemon';
import { activity, LISTS, PROJECTS, projects, SHORT, spend } from './data';

const test = base.extend<{ open: (address: string, answers: Answers) => Promise<void> }>({
  open: async ({ page }, use) => {
    let running: Daemon | null = null;
    const wrong: string[] = [];

    page.on('pageerror', (error) => wrong.push(error.message));

    await use(async (address, answers) => {
      running = await daemon(answers);
      await page.goto(running.url + address);
      await page.evaluate(() => document.fonts.ready);
    });

    const unanswered = (running as Daemon | null)?.unanswered ?? [];
    await (running as Daemon | null)?.close();

    expect(unanswered, 'reads the stand-in daemon has no answer for').toEqual([]);
    expect(wrong, 'errors on the page').toEqual([]);
  },
});

type Box = [number, number, number, number];

/** Where each element is and how big, to a tenth of a pixel. */
const boxes = (of: Locator): Promise<Box[]> =>
  of.evaluateAll((all) =>
    all.map((one) => {
      const { x, y, width, height } = one.getBoundingClientRect();

      return [x, y, width, height].map((side) => Math.round(side * 10) / 10) as [number, number, number, number];
    }),
  );

/** The same, once it has held still for a fifth of a second: the page travels into place as it opens. */
async function settled(page: Page, of: Locator): Promise<Box[]> {
  let last = await boxes(of);

  await expect(async () => {
    const before = last;
    await page.waitForTimeout(200);
    last = await boxes(of);
    expect(last).toEqual(before);
  }).toPass({ timeout: 8_000 });

  return last;
}

const barBottom = (page: Page) => page.locator('#modebar').evaluate((bar) => bar.getBoundingClientRect().bottom);

test.describe('a list longer than the window', () => {
  test.use({ viewport: { width: 2560, height: 1440 } });

  for (const { page: name, address, list, entry, main, answers } of LISTS) {
    test(`${name}: scrolling the list to its end leaves what is picked where it was`, async ({ page, open }) => {
      await open(address, answers);
      await expect(page.locator(entry)).toHaveCount(150);

      const before = await settled(page, page.locator(main));
      await page.locator(list).hover({ position: { x: 100, y: 300 } });

      // Past the end as well: what is left over must not pass to the page.
      await expect(async () => {
        await page.mouse.wheel(0, 4_000);
        await expect(page.locator(entry).last()).toBeInViewport({ timeout: 100 });
      }).toPass({ timeout: 10_000 });
      await page.mouse.wheel(0, 4_000);

      expect(await settled(page, page.locator(main))).toEqual(before);
    });

    test(`${name}: scrolling the page leaves the top of the list below the mode bar`, async ({ page, open }) => {
      await open(address, answers);
      await expect(page.locator(entry)).toHaveCount(150);
      await settled(page, page.locator(main));

      await page.evaluate(() => window.scrollTo(0, 700));
      const [[, top]] = await settled(page, page.locator(list));
      const bar = await barBottom(page);

      expect(await page.evaluate(() => window.scrollY), 'the page has something to scroll').toBeGreaterThan(300);
      expect(top).toBeGreaterThanOrEqual(bar);
      expect(top).toBeLessThan(bar + 60);
    });
  }
});

test.describe('a window too narrow for columns', () => {
  test.use({ viewport: { width: 700, height: 900 } });

  for (const { page: name, bare, list, entry, main, answers } of LISTS.filter((one) => one.bare)) {
    test(`${name}: what is chosen goes above the list, in view`, async ({ page, open }) => {
      await open(bare!, answers);

      if (name === 'Commands') {
        await page.locator('aside.memside summary').first().click();
      }

      await page.locator(entry).last().click();
      await expect(page.locator(`${entry}[aria-current="page"]`)).toHaveCount(1);

      const [[, chosen]] = await settled(page, page.locator(main));
      const [[, listed]] = await boxes(page.locator(list));

      expect(chosen).toBeLessThan(listed);
      expect(chosen).toBeGreaterThanOrEqual(await barBottom(page));
      expect(chosen).toBeLessThan(900);
    });
  }
});

for (const width of [2560, 1280, 375]) {
  test(`Projects at ${width}px: no tile moves as its counts arrive, or when one cannot be read`, async ({ page, open }) => {
    await page.setViewportSize({ width, height: 1000 });

    // Each read is held until the test lets it go, one at a time. They go in
    // the order they come, because a browser asks for six things at once and
    // keeps the rest back.
    const held: { read: string; go: () => void; fail: () => void }[] = [];
    const hold = (read: string) => new Promise<void>((go, fail) => held.push({ read, go, fail: () => fail(new Fails('It could not be read.')) }));
    const tiles = page.locator('a[href^="#projects/project-"]');

    await open('#projects', projects(hold));
    await expect(tiles).toHaveCount(PROJECTS.length);

    const before = await settled(page, tiles);
    await expect(tiles.first()).not.toContainText('doing');

    for (let ended = 0; ended < PROJECTS.length + 2; ended++) {
      await expect.poll(() => held.length).toBeGreaterThan(0);

      const { read, go, fail } = held.shift()!;

      if (read === 'task list project-1') {
        fail();
        await page.waitForTimeout(100);
      } else {
        go();

        const tile = tiles.nth(read.startsWith('task') ? Number(read.split('-').pop()) : 5);
        await expect(tile).toContainText(read === 'drift' ? '12 to put right' : read === 'idea list' ? '9 ideas' : '12 doing');
      }

      expect(await boxes(tiles), `after ${read}`).toEqual(before);
    }

    await expect(tiles.nth(1)).not.toContainText('doing');
  });
}

test.describe('text somebody else wrote', () => {
  for (const [name, address, answers, row, longs] of [
    ['Spend', '#spend', spend, '.rowsx li', 2],
    ['Activity', '#activity', activity, 'aside.memside li', 1],
  ] as const) {
    test(`${name}: a long one shows two lines and opens in place, a short one has no button`, async ({ page, open }) => {
      await open(address, answers);

      const long = page.locator(row).filter({ hasText: 'Sentence 40 of' });
      await expect(long).toHaveCount(longs);

      for (const one of await long.all()) {
        const text = one.locator('.ls-long-text');
        const lines = () => text.evaluate((box) => Math.round(box.getBoundingClientRect().height / parseFloat(getComputedStyle(box).lineHeight)));

        await expect(one.getByRole('button', { name: 'Show all' })).toHaveAttribute('aria-expanded', 'false');
        expect(await lines()).toBe(2);

        await one.getByRole('button', { name: 'Show all' }).click();
        await expect(one.getByRole('button', { name: 'Show less' })).toHaveAttribute('aria-expanded', 'true');
        expect(await lines()).toBeGreaterThan(2);
        expect(await text.evaluate((box) => box.scrollHeight - box.clientHeight), 'all of it is shown').toBeLessThanOrEqual(1);
        expect(new URL(page.url()).hash, 'opening it goes nowhere').toBe(address);
      }

      const short = page.locator(row).filter({ hasText: SHORT });
      await expect(short).toHaveCount(longs);
      await expect(short.getByRole('button', { name: /^Show/ })).toHaveCount(0);
    });
  }
});

test('Spend: the token totals stand clear of what is under them', async ({ page, open }) => {
  await open('#spend', spend);

  const [[, , , height]] = await settled(page, page.locator('section[aria-labelledby="sp-usage"]'));
  const under = page.locator('section[aria-labelledby="sp-where"]');
  const totals = page.getByText('tokens billed as input', { exact: true });
  const since = page.getByText('Since 2026-01-01', { exact: false });

  await expect(totals).toBeVisible();
  expect(height).toBeGreaterThan(100);
  expect(await since.evaluate((line) => line.getBoundingClientRect().bottom)).toBeLessThanOrEqual((await boxes(under))[0][1]);
});

test.describe('hovering', () => {
  test.use({ viewport: { width: 1440, height: 1000 } });

  for (const [name, address, answers, what] of [
    ...LISTS.map((one) => [one.page, one.address, one.answers, one.entry] as const),
    ['Projects', '#projects', projects(async () => undefined), 'a[href^="#projects/project-"]'] as const,
  ]) {
    test(`${name}: moves nothing`, async ({ page, open }) => {
      await open(address, answers);

      const all = page.locator(what);
      await expect(all.first()).toBeVisible();
      const before = await settled(page, all);

      for (let index = 0; index < 5; index++) {
        await all.nth(index).hover();
        expect(await settled(page, all), `over number ${index + 1}`).toEqual(before);
      }
    });
  }
});
