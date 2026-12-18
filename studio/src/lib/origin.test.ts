// One key per control and subject, so two controls never follow each
// other's job.
import { describe, expect, it } from 'vitest';
import { originOf, pageOfOrigin } from './origin';

describe('originOf', () => {
  it('gives two subjects two keys', () => {
    expect(originOf('ideas', 'idea refine', 'a')).not.toBe(originOf('ideas', 'idea refine', 'b'));
  });

  it('encodes a slash in a subject, so it cannot read as a boundary', () => {
    expect(originOf('teams', 'team start', 'a/b')).toBe('teams/team%20start/a%2Fb');
    expect(originOf('teams', 'team start', 'a/b')).not.toBe(originOf('teams', 'team start/a', 'b'));
  });

  it('reads the page back from a key', () => {
    expect(pageOfOrigin(originOf('about', 'update'))).toBe('about');
  });
});
