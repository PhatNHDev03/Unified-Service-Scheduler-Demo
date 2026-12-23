// The only place that talks to the API. It never retries and never changes a response, so it cannot hide a backend defect.

export interface Slot { startUtc: string; endUtc: string }
export interface Problem {
  code?: string;
  detail?: string;
  traceId?: string;
  errors?: Record<string, string[]>;
  suggestedSlots?: Slot[];
}
export interface Dealership { id: string; name: string; address: string; timeZone: string; openTime: string; closeTime: string; isActive: boolean }
export interface ServiceType { id: string; name: string; durationMinutes: number; requiredBayType: string }
export interface Vehicle { id: string; vin: string; make: string; model: string; year: number }
export interface Availability { timeZone: string; durationMinutes: number; slots: Slot[] }
export interface Appointment {
  id: string; dealershipId: string; customerId: string; vehicleId: string; serviceTypeId: string;
  technicianId: string; serviceBayId: string; startUtc: string; endUtc: string; status: string;
}
export interface BookingRequest {
  dealershipId: string; customerId: string; vehicleId: string; serviceTypeId: string; startUtc: string;
}

export interface LogEntry {
  id: number;
  method: string;
  url: string;
  idempotencyKey?: string;
  requestBody?: string;
  status: number;
  location?: string;
  responseBody: string;
  latencyMs: number;
}

export interface ApiResult<T> {
  ok: boolean;
  status: number;
  body: T | null;
  problem: Problem | null;
  location?: string;
  contentType?: string;
}

export interface SendOptions {
  body?: unknown;
  /** Sent as it is, to show what the API does with a broken body. */
  rawBody?: string;
  idempotencyKey?: string;
}

type Fetch = (url: string, init?: RequestInit) => Promise<Response>;

export function createApi(fetchImpl: Fetch, onLog: (entry: LogEntry) => void, origin: string) {
  let nextId = 1;

  async function send<T = unknown>(method: string, path: string, options: SendOptions = {}): Promise<ApiResult<T>> {
    const requestBody = options.rawBody ?? (options.body === undefined ? undefined : JSON.stringify(options.body));
    const headers: Record<string, string> = {};
    if (requestBody !== undefined) headers['Content-Type'] = 'application/json';
    if (options.idempotencyKey) headers['Idempotency-Key'] = options.idempotencyKey;

    const started = performance.now();
    let status = 0;
    let location: string | undefined;
    let text = '';
    let contentType: string | undefined;
    try {
      const response = await fetchImpl(path, { method, headers, body: requestBody });
      status = response.status;
      location = response.headers.get('Location') ?? undefined;
      contentType = response.headers.get('Content-Type') ?? undefined;
      text = await response.text();
    } catch (error) {
      text = String(error);
    }

    onLog({
      id: nextId++, method, url: origin + path, idempotencyKey: options.idempotencyKey, requestBody,
      status, location, responseBody: text, latencyMs: Math.round(performance.now() - started),
    });

    let parsed: unknown = null;
    try {
      parsed = text ? JSON.parse(text) : null;
    } catch {
      // Not JSON (a network error message, or a proxy page): the raw text is in the log.
    }
    const ok = status >= 200 && status < 300;
    return { ok, status, location, contentType, body: ok ? (parsed as T | null) : null, problem: ok ? null : (parsed as Problem | null) };
  }

  return {
    send,
    dealerships: () => send<{ items: Dealership[] }>('GET', '/v1/dealerships?limit=100'),
    serviceTypes: () => send<{ items: ServiceType[] }>('GET', '/v1/service-types'),
    vehicles: (customerId: string) => send<{ items: Vehicle[] }>('GET', `/v1/customers/${customerId}/vehicles`),
    availability: (dealershipId: string, serviceTypeId: string, date: string) =>
      send<Availability>('GET', `/v1/availability?${new URLSearchParams({ dealershipId, serviceTypeId, date })}`),
    book: (request: BookingRequest, idempotencyKey: string) =>
      send<Appointment>('POST', '/v1/appointments', { body: request, idempotencyKey }),
    appointment: (id: string) => send<Appointment>('GET', `/v1/appointments/${id}`),
    cancel: (id: string) => send<null>('DELETE', `/v1/appointments/${id}`),
  };
}

export type Api = ReturnType<typeof createApi>;
