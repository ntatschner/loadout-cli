// A stand-in for the daemon: the committed build, and invented answers to the
// reads its pages make. A read nobody has given an answer to is kept in
// unanswered, which the tests refuse, so an API that moves on is noticed here
// rather than quietly leaving a page half drawn.
import { createServer, type ServerResponse } from 'node:http';
import { readFile } from 'node:fs/promises';
import type { AddressInfo } from 'node:net';
import { extname, join, normalize, sep } from 'node:path';
import { fileURLToPath } from 'node:url';

/** The build to serve. STUDIO_BUILD names another, such as one from before a fix, to see the tests fail on it. */
const BUILD = process.env.STUDIO_BUILD ?? fileURLToPath(new URL('../../src/Loadout.Core/Teams/Daemon/Studio', import.meta.url));

const TYPES: Record<string, string> = {
  '.html': 'text/html; charset=utf-8',
  '.js': 'text/javascript',
  '.css': 'text/css',
  '.woff2': 'font/woff2',
  '.png': 'image/png',
  '.json': 'application/json',
  '.webmanifest': 'application/manifest+json',
};

/** Thrown by an answer to have the read fail, as a command that exits badly does. */
export class Fails extends Error {}

export type Answer = (words: string[]) => unknown;

export interface Answers {
  /** GETs, by path. */
  gets?: Record<string, unknown>;
  /** Commands a page reads with, by path, as 'task list'. */
  reads?: Record<string, Answer>;
}

export interface Daemon {
  url: string;
  unanswered: string[];
  close: () => Promise<void>;
}

const STARTED = '2026-01-05T09:00:00Z';

const GETS: Record<string, unknown> = {
  '/api/v1/signed-in': { signedIn: true },
  '/api/v1/about': { version: '0.0.0', platform: 'test', port: 0, watchOnly: false, isDaemon: true, triggers: true, hostsSessions: true, startsSessions: true, pseudoTerminal: null, attachPassphrase: false },
  '/api/v1/preferences': { halo: 'orbit', theme: 'light', accent: 'cyan', density: 'comfortable', motion: 'full', backdrop: 'plain', idleAfter: 10, layoutLens: null, layoutMap: null, panels: { lens: [], map: [] }, views: {} },
  '/api/v1/update': { current: '0.0.0', available: null, isNewer: false, notes: null, checkedAt: null, problem: null, channel: null, canRollBack: false, automatic: false, runs: 0, hosted: 0, pending: null },
  '/api/runs': { runs: [] },
  '/api/ideas': { ideas: [], busy: [] },
  '/api/tasks': { lists: [], team: '' },
  '/api/v1/sessions': [],
  '/api/v1/jobs': [],
  '/api/v1/commands': [],
  '/api/v1/projects': [],
  '/api/v1/history': [],
  '/api/v1/history/lost': [],
  '/api/v1/eventlog/unread': { unread: 0 },
};

function send(response: ServerResponse, status: number, type: string, body: string | Buffer) {
  response.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-store' });
  response.end(body);
}

export async function daemon({ gets = {}, reads = {} }: Answers): Promise<Daemon> {
  const answers = { ...GETS, ...gets };
  const unanswered: string[] = [];

  const server = createServer(async (request, response) => {
    const path = decodeURIComponent(new URL(request.url ?? '/', 'http://localhost').pathname);
    const json = (body: unknown) => send(response, 200, 'application/json', JSON.stringify(body));

    if (path === '/studio' || path.startsWith('/studio/')) {
      const file = normalize(join(BUILD, path.slice('/studio/'.length) || 'index.html'));

      try {
        if (!file.startsWith(normalize(BUILD) + sep)) {
          throw new Error('outside the build');
        }

        send(response, 200, TYPES[extname(file)] ?? 'application/octet-stream', await readFile(file));
      } catch {
        unanswered.push(`GET ${path}`);
        send(response, 404, 'text/plain', 'Not in the build.');
      }

      return;
    }

    // Held open and silent: nothing changes unless a test says so.
    if (path === '/api/v1/events') {
      response.writeHead(200, { 'Content-Type': 'text/event-stream' });
      response.write(': open\n\n');

      return;
    }

    if (request.method === 'GET' && path in answers) {
      json(answers[path]);

      return;
    }

    if (request.method === 'POST' && path === '/api/v1/read') {
      let text = '';

      for await (const chunk of request) {
        text += chunk;
      }

      const asked = JSON.parse(text) as { path: string; words: string[] };
      const answer = reads[asked.path];
      const job = { id: 'read', path: asked.path, line: `loadout ${asked.path}`, startedAt: STARTED, endedAt: STARTED, truncated: false };

      if (answer) {
        try {
          json({ ...job, state: 'done', exitCode: 0, output: JSON.stringify(await answer(asked.words)), error: null });
        } catch (error) {
          json({ ...job, state: 'failed', exitCode: 1, output: null, error: (error as Error).message });
        }

        return;
      }

      unanswered.push(`read ${asked.path} ${asked.words.join(' ')}`);
    } else {
      unanswered.push(`${request.method} ${path}`);
    }

    send(response, 404, 'text/plain', 'Nothing answers this here.');
  });

  await new Promise<void>((listening) => server.listen(0, '127.0.0.1', listening));

  return {
    url: `http://127.0.0.1:${(server.address() as AddressInfo).port}/studio/`,
    unanswered,
    close: () =>
      new Promise((closed) => {
        server.close(() => closed());
        server.closeAllConnections();
      }),
  };
}
