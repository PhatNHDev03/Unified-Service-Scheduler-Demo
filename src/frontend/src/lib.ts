// Pure helpers. No business rules here: opening hours, the grid and overlap are decided by the API only (spec 012).
import type { Problem } from './api';

export function localTime(utcIso: string, timeZone: string): string {
  return new Intl.DateTimeFormat('en-GB', { timeZone, hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .format(new Date(utcIso));
}

export function localDateTime(utcIso: string, timeZone: string): string {
  const date = new Intl.DateTimeFormat('en-GB', { timeZone, day: 'numeric', month: 'short', year: 'numeric' })
    .format(new Date(utcIso));
  return `${date}, ${localTime(utcIso, timeZone)}`;
}

/** YYYY-MM-DD, `days` after `from` (counted on the UTC calendar). */
export function isoDatePlusDays(from: Date, days: number): string {
  const date = new Date(from.getTime());
  date.setUTCDate(date.getUTCDate() + days);
  return date.toISOString().slice(0, 10);
}

const messages: Record<string, string> = {
  no_resources_available: 'No qualified technician and matching bay are both free at that time.',
  booking_contention: 'Other requests took this slot first. Please pick another time.',
  vehicle_already_booked: 'This vehicle already has a booking at that time.',
  start_in_past: 'That time is in the past.',
  start_off_grid: 'Bookings start on a quarter hour.',
  outside_opening_hours: 'That time is outside the opening hours.',
  start_out_of_range: 'That date is too far in the future.',
  vehicle_not_owned: 'That vehicle does not belong to this customer.',
  appointment_already_started: 'This appointment has started and can no longer be cancelled.',
  idempotency_key_reused: 'This request key was already used for a different booking.',
};

/** One sentence for a failed call, chosen by the API's stable `code`. */
export function describeProblem(status: number, problem: Problem | null): string {
  if (status === 0) return 'The API could not be reached.';
  if (status >= 500) return `The server failed (${status}). Trace id: ${problem?.traceId ?? 'none'}.`;
  if (problem?.code === 'validation_failed' && problem.errors) {
    return Object.values(problem.errors).flat().join(' ');
  }
  return messages[problem?.code ?? ''] ?? problem?.detail ?? `Request failed (${status}).`;
}

/** True only for the whole error contract (spec 010): the status, the problem+json media type and the stable code. */
export function isProblemResponse(
  result: { status: number; contentType?: string; problem: Problem | null },
  status: number,
  code: string,
): boolean {
  return result.status === status
    && (result.contentType ?? '').startsWith('application/problem+json')
    && result.problem?.code === code;
}

/** What the race input means: a whole number from 2 to 50, or 20 when it is not a number. */
export function clampRaceCount(text: string): number {
  const value = Math.trunc(Number(text));
  if (text.trim() === '' || !Number.isFinite(value)) return 20;
  return Math.min(50, Math.max(2, value));
}

export function summarizeRace(statuses: number[]) {
  const summary = { created: 0, conflict: 0, serverError: 0, other: 0 };
  for (const status of statuses) {
    if (status === 201) summary.created++;
    else if (status === 409) summary.conflict++;
    else if (status >= 500) summary.serverError++;
    else summary.other++;
  }
  return summary;
}

export function toCurl(request: { method: string; url: string; idempotencyKey?: string; requestBody?: string }): string {
  const quote = (value: string) => `'${value.replaceAll("'", `'\\''`)}'`;
  const parts = [`curl -X ${request.method} ${quote(request.url)}`];
  if (request.idempotencyKey) parts.push(`-H ${quote(`Idempotency-Key: ${request.idempotencyKey}`)}`);
  if (request.requestBody !== undefined) {
    parts.push(`-H 'Content-Type: application/json'`, `-d ${quote(request.requestBody)}`);
  }
  return parts.join(' ');
}
