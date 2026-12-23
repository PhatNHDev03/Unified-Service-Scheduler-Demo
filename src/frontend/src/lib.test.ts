import { describe, expect, it } from 'vitest';
import { clampRaceCount, describeProblem, isProblemResponse, isoDatePlusDays, localDateTime, localTime, summarizeRace, toCurl } from './lib';

describe('time labels', () => {
  it('shows the dealership-local time, not the browser time', () => {
    expect(localTime('2027-01-12T02:00:00Z', 'Asia/Ho_Chi_Minh')).toBe('09:00');
    expect(localTime('2027-01-12T09:00:00Z', 'Europe/London')).toBe('09:00');
  });

  it('follows daylight saving time', () => {
    expect(localTime('2027-03-29T07:30:00Z', 'Europe/London')).toBe('08:30');
  });

  it('includes the local date, which can differ from the UTC date', () => {
    expect(localDateTime('2027-01-11T20:00:00Z', 'Asia/Ho_Chi_Minh')).toContain('12 Jan 2027');
  });

  it('adds calendar days', () => {
    expect(isoDatePlusDays(new Date(Date.UTC(2026, 11, 31, 12)), 1)).toBe('2027-01-01');
  });
});

describe('describeProblem', () => {
  it('chooses the sentence by code, never by the detail text', () => {
    const text = describeProblem(409, { code: 'vehicle_already_booked', detail: 'anything' });
    expect(text).toBe('This vehicle already has a booking at that time.');
  });

  it('shows the API detail for a code it does not know', () => {
    expect(describeProblem(409, { code: 'something_new', detail: 'From the API.' })).toBe('From the API.');
  });

  it('lists the field messages of a validation error', () => {
    const text = describeProblem(400, {
      code: 'validation_failed',
      errors: { date: ['date must be a calendar date.'] },
    });
    expect(text).toContain('date must be a calendar date.');
  });

  it('quotes the traceId of a server error', () => {
    expect(describeProblem(500, { code: 'internal_error', traceId: 'abc-123' })).toContain('abc-123');
  });

  it('explains a request that never reached the server', () => {
    expect(describeProblem(0, null)).toContain('could not be reached');
  });
});

describe('isProblemResponse', () => {
  const good = { status: 404, contentType: 'application/problem+json; charset=utf-8', problem: { code: 'not_found' } };

  it('accepts the expected status, media type and code', () => {
    expect(isProblemResponse(good, 404, 'not_found')).toBe(true);
  });

  it.each([
    { ...good, status: 500 },
    { ...good, contentType: 'text/html' },
    { ...good, contentType: undefined },
    { ...good, problem: null },
    { ...good, problem: { code: 'something_else' } },
  ])('rejects %o', (result) => {
    expect(isProblemResponse(result, 404, 'not_found')).toBe(false);
  });
});

describe('clampRaceCount', () => {
  it.each([['15', 15], ['1', 2], ['500', 50], ['', 20], ['abc', 20], ['7.9', 7]])('reads %j as %i requests', (text, expected) => {
    expect(clampRaceCount(text)).toBe(expected);
  });
});

describe('summarizeRace', () => {
  it('counts winners, conflicts, server errors and the rest', () => {
    expect(summarizeRace([201, 409, 409, 500, 503, 422, 0])).toEqual({
      created: 1,
      conflict: 2,
      serverError: 2,
      other: 2,
    });
  });
});

describe('toCurl', () => {
  it('builds a command that repeats the request', () => {
    const curl = toCurl({
      method: 'POST',
      url: 'http://127.0.0.1:8080/v1/appointments',
      idempotencyKey: 'k1',
      requestBody: '{"a":"it\'s"}',
    });

    expect(curl).toContain("curl -X POST 'http://127.0.0.1:8080/v1/appointments'");
    expect(curl).toContain("-H 'Idempotency-Key: k1'");
    expect(curl).toContain(`-d '{"a":"it'\\''s"}'`);
  });
});
