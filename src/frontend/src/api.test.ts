import { describe, expect, it, vi } from 'vitest';
import { createApi, type LogEntry } from './api';

function respond(status: number, body: unknown, headers: Record<string, string> = {}) {
  return vi.fn(async (_url: string, _init?: RequestInit) =>
    new Response(body === null ? null : JSON.stringify(body), { status, headers }),
  );
}

describe('createApi', () => {
  it('sends the Idempotency-Key with a booking and reports the Location', async () => {
    const fetchFake = respond(201, { id: 'a1' }, { Location: '/v1/appointments/a1' });
    const log: LogEntry[] = [];
    const api = createApi(fetchFake, (entry) => log.push(entry), 'http://host');

    const result = await api.send('POST', '/v1/appointments', { body: { x: 1 }, idempotencyKey: 'key-1' });

    const init = fetchFake.mock.calls[0][1]!;
    expect((init.headers as Record<string, string>)['Idempotency-Key']).toBe('key-1');
    expect(init.body).toBe('{"x":1}');
    expect(result.status).toBe(201);
    expect(result.location).toBe('/v1/appointments/a1');
    expect(log).toHaveLength(1);
    expect(log[0].url).toBe('http://host/v1/appointments');
  });

  it('reports the media type of the response', async () => {
    const api = createApi(respond(404, { code: 'not_found' }, { 'Content-Type': 'application/problem+json' }), () => {}, 'http://host');

    const result = await api.send('GET', '/v1/nothing');

    expect(result.contentType).toBe('application/problem+json');
  });

  it('accepts a 204 without a body', async () => {
    const api = createApi(respond(204, null), () => {}, 'http://host');

    const result = await api.send('DELETE', '/v1/appointments/a1');

    expect(result.status).toBe(204);
    expect(result.body).toBeNull();
  });

  it('never retries, and reports a network failure as status 0', async () => {
    const fetchFake = vi.fn(async () => {
      throw new TypeError('offline');
    });
    const api = createApi(fetchFake, () => {}, 'http://host');

    const result = await api.send('GET', '/v1/dealerships');

    expect(result.status).toBe(0);
    expect(fetchFake).toHaveBeenCalledTimes(1);
  });
});
