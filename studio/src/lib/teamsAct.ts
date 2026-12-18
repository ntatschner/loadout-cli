// What the Teams pages do to a run, each through the daemon's own route for
// it and each said back with the command it runs: answering a question,
// holding, stopping, changing what it may spend, saying something to the
// lead. The words match the classic dashboard's mapping (DashboardActions).
import * as api from './api';
import { quoted } from './commands';
import { originOf } from './origin';
import { studio } from './state.svelte';
import { gateLine, type GateAnswer } from './teams';

export function answerGate(run: string, gate: string | null | undefined, send: GateAnswer): Promise<boolean> {
  // Sending a question back is a flag, not an answer: an answer beside it is
  // passed to the command too, which refuses the pair.
  const body: Record<string, string | boolean> = send.thinkAgain ? { gate: gate ?? '', thinkAgain: true } : { gate: gate ?? '', answer: send.answer };

  if (send.instead) {
    body.instead = send.instead;
  }

  if (send.reason) {
    body.reason = send.reason;
  }

  const rest = send.thinkAgain
    ? '--think-again'
    : `--answer ${quoted(send.answer)}${send.instead ? ` --instead ${quoted(send.instead)}` : ''}`;

  return studio.perform(
    () => api.runs.act(run, 'gate', body),
    send.thinkAgain ? 'Sent back to the lead to think again' : `You answered: ${send.answer}`,
    gateLine(run, gate, rest) + (send.reason ? ` --reason ${quoted(send.reason)}` : ''),
  );
}

export const runLines = {
  hold: (run: string) => `$ loadout team halt ${run} --pause`,
  carryOn: (run: string) => `$ loadout team halt ${run} --resume`,
  stop: (run: string) => `$ loadout team halt ${run}`,
  budget: (run: string, usd: string) => `$ loadout team budget ${run} --usd ${usd || '<figure or none>'}`,
  message: (run: string, message: string) => `$ loadout team message ${run} --message ${quoted(message || '…')}`,
  pickUp: (run: string, answers: string[] = [], without = false) =>
    `$ loadout team resume ${run}${answers.map((one) => ` --answer ${quoted(one)}`).join('')}${without ? ' --without-answers' : ''}`,
  forget: (run: string) => `$ loadout team runs remove ${run}`,
  close: (run: string) => `$ loadout team runs close ${run}`,
  pr: (run: string, node: string) => `$ loadout team pr ${run} --node ${node} --draft`,
  check: (run: string, number: number) => `$ loadout team handover ${run} --check ${number}`,
  accept: (run: string, id: string) => `$ loadout team follow-ups accept ${run} ${id}`,
  revoke: (run: string, role: string, rule: string) => `$ loadout team grants revoke ${run} --role ${quoted(role)} --rule ${quoted(rule)}`,
  allow: (run: string, what: string, role = '') =>
    `$ loadout team grants allow ${run} --allow ${quoted(what || '<command or tool>')}${role ? ` --role ${quoted(role)}` : ''}`,
  autonomy: (run: string, to: string) => `$ loadout team autonomy ${run} --to ${to || '<manual, supervised or autonomous>'}`,
  dismiss: (run: string, id: string, why = '') => `$ loadout team follow-ups dismiss ${run} ${id}${why ? ` --why ${quoted(why)}` : ''}`,
};

export const hold = (run: string) => studio.perform(() => api.runs.act(run, 'pause'), 'It holds after this round', runLines.hold(run));
export const carryOn = (run: string) => studio.perform(() => api.runs.act(run, 'resume'), 'It carries on', runLines.carryOn(run));
export const stop = (run: string) => studio.perform(() => api.runs.act(run, 'stop'), 'It stops after this round', runLines.stop(run));
// One answer per question it stopped on, in order, or none at all and a
// choice to carry on without: the command refuses a run with questions open
// and neither, rather than hand its lead the same questions again.
export const pickUp = (run: string, answers: string[] = [], without = false) =>
  studio.perform(
    () =>
      api.runs.act(run, 'pickup', {
        ...(answers.length > 0 ? { answers } : without ? { withoutAnswers: true } : {}),
        origin: originOf('teams', 'team resume', run),
      }),
    answers.length > 0 ? 'Picked up with your answers' : without ? 'Picked up without answers' : 'Picked up where it stopped',
    runLines.pickUp(run, answers, without),
  );
// One item of what a run handed over, by its number. The last one ticked
// judges the run again, which the daemon starts and does not wait out.
export const checkOff = (run: string, number: number) =>
  studio.perform(() => api.runs.act(run, 'check', { checks: [String(number)] }), `Ticked off: number ${number}`, runLines.check(run, number));
// What a run left for later: made a task on the run's project, or dropped
// so it is not offered again, each by its id such as F1.
export const acceptFollowUp = (run: string, id: string) =>
  studio.perform(() => api.runs.act(run, 'followup-accept', { followUps: [id] }), `Made ${id} a task`, runLines.accept(run, id));
export const dismissFollowUp = (run: string, id: string, why = '') =>
  studio.perform(
    () => api.runs.act(run, 'followup-dismiss', why ? { followUps: [id], reason: why } : { followUps: [id] }),
    `Dismissed ${id}`,
    runLines.dismiss(run, id, why),
  );
export const revokeGrant = (run: string, role: string, rule: string, then: () => Promise<unknown>) =>
  studio.perform(() => api.runs.act(run, 'grant-revoke', { role, rule }), `${role} will ask again`, runLines.revoke(run, role, rule), then);
/** Allows a command or tool for a run that is going: every role, or one where given. */
export const allowGrant = (run: string, what: string, role: string, then: () => Promise<unknown>) =>
  studio.perform(
    () => api.runs.act(run, 'grant-allow', role ? { rule: what, role } : { rule: what }),
    `${role || 'Every role'} may use ${what} without asking`,
    runLines.allow(run, what, role),
    then,
  );
export const setAutonomy = (run: string, to: string) =>
  studio.perform(() => api.runs.act(run, 'autonomy', { autonomy: to }), `Now ${to}: its nodes at their next call, the run from its next round`, runLines.autonomy(run, to));
export const forget = (run: string) => studio.perform(() => api.runs.act(run, 'forget'), 'Forgotten, to the bin', runLines.forget(run));
export const close = (run: string, confirmed: boolean) =>
  studio.perform(() => api.runs.act(run, 'close', { confirmed }), 'Ended: nothing was driving it', runLines.close(run) + (confirmed ? ' --yes' : ''));
export const setBudget = (run: string, usd: string) => studio.perform(() => api.runs.act(run, 'budget', { budget: usd }), `It may spend ${/^none$/i.test(usd) ? 'without a cap' : `$${usd}`}`, runLines.budget(run, usd));
export const tellLead = (run: string, message: string) => studio.perform(() => api.runs.act(run, 'message', { message }), 'Sent to the lead', runLines.message(run, message));
