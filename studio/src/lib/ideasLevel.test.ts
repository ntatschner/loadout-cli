// The objectivity level and concern helpers: what the picker shows as chosen,
// the line beside it, which of a concern's sources become links, and the
// words a confirmed plan preview adds to 'idea accept'.
import { describe, expect, it } from 'vitest';
import { LEVEL_DEFAULT, levelChosen, levelSaid, sourceLink } from './ideas';
import { holdWords } from './plans';

describe('levelChosen', () => {
  it('is the idea’s own level, or default when it follows the machine', () => {
    expect(levelChosen({ effective: 'challenge', source: 'idea', own: 'challenge' })).toBe('challenge');
    expect(levelChosen({ effective: 'balanced', source: 'machine', own: null })).toBe(LEVEL_DEFAULT);
    expect(levelChosen(undefined)).toBe(LEVEL_DEFAULT);
  });
});

describe('levelSaid', () => {
  it('names whose level it is, and says when the plan was made at another', () => {
    expect(levelSaid({ effective: 'balanced', source: 'machine' }, 'balanced')).toBe("follows this machine's idea-objectivity, balanced");
    expect(levelSaid({ effective: 'challenge', source: 'idea', changed: true }, 'balanced'))
      .toBe("this idea's own; the plan there now was made at balanced, so the next round looks at it again at challenge");
  });
});

describe('sourceLink', () => {
  it('links only http and https addresses', () => {
    expect(sourceLink(' https://sqlite.org/whentouse.html ')).toBe('https://sqlite.org/whentouse.html');
    expect(sourceLink('http://example.org/')).toBe('http://example.org/');
    expect(sourceLink('javascript:alert(1)')).toBeNull();
    expect(sourceLink('data:text/html,hi')).toBeNull();
    expect(sourceLink('the SQLite docs')).toBeNull();
  });
});

describe('holdWords', () => {
  it('holds accept to the hash, and adds --yes only when the preview showed a disagreement', () => {
    expect(holdWords({ id: 'i', state: 'preview', hash: 'h' })).toEqual(['--plan-hash=h']);
    expect(holdWords({ id: 'i', state: 'preview', hash: 'h', disagreements: [] })).toEqual(['--plan-hash=h']);
    expect(holdWords({ id: 'i', state: 'preview', hash: 'h', disagreements: ['C1 argues for X'] })).toEqual(['--plan-hash=h', '--yes']);
    expect(holdWords({ id: 'i', state: 'written', hash: 'h', disagreements: ['C1'] })).toEqual([]);
  });
});
