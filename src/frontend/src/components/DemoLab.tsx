import { useState, type ReactNode } from 'react';
import type { Api, ApiResult, Appointment, BookingRequest } from '../api';
import { dealershipIds, seededVehicles, serviceIds } from '../demoData';
import { clampRaceCount, isoDatePlusDays, isProblemResponse, summarizeRace } from '../lib';

/** One result line: did the API do what it promises, and what did it do. */
type Say = (passed: boolean, text: string) => void;

// Every scenario picks a random far-off date and cancels what it booked, so it can be run again and again.
async function freeSlot(api: Api, serviceTypeId: string): Promise<{ date: string; startUtc: string }> {
  const date = isoDatePlusDays(new Date(), 30 + Math.floor(Math.random() * 300));
  const result = await api.availability(dealershipIds.saigon, serviceTypeId, date);
  const startUtc = result.body?.slots[0]?.startUtc;
  if (!startUtc) throw new Error(`No free slot on ${date} (status ${result.status}). Run it again.`);
  return { date, startUtc };
}

function request(vehicle: number, serviceTypeId: string, startUtc: string): BookingRequest {
  return { dealershipId: dealershipIds.saigon, serviceTypeId, startUtc, ...seededVehicles[vehicle] };
}

async function cancelAll(api: Api, say: Say, results: ApiResult<Appointment>[]) {
  const ids = [...new Set(results.flatMap((result) => (result.body ? [result.body.id] : [])))];
  for (const id of ids) {
    const result = await api.cancel(id);
    say(result.status === 204, `Clean up: cancelled ${id} (${result.status})`);
  }
}

async function doubleBook(api: Api, say: Say) {
  const { startUtc } = await freeSlot(api, serviceIds.brakeService);
  const first = await api.book(request(0, serviceIds.brakeService, startUtc), crypto.randomUUID());
  say(first.status === 201, `First customer books ${startUtc}: ${first.status}`);
  const second = await api.book(request(1, serviceIds.brakeService, startUtc), crypto.randomUUID());
  const suggested = second.problem?.suggestedSlots?.length ?? 0;
  say(second.status === 409 && suggested > 0, `Second customer, same slot: ${second.status} ${second.problem?.code ?? ''}, ${suggested} other times suggested`);
  // The third thing that cannot be in two places: the first customer's car, asking for the free Alignment bay.
  const sameCar = await api.book(request(0, serviceIds.wheelAlignment, startUtc), crypto.randomUUID());
  say(sameCar.problem?.code === 'vehicle_already_booked', `Same car, another service at that time: ${sameCar.status} ${sameCar.problem?.code ?? ''}`);
  await cancelAll(api, say, [first, second, sameCar]);
}

async function race(api: Api, say: Say, count: number) {
  const { startUtc } = await freeSlot(api, serviceIds.wheelAlignment);
  const results = await Promise.all(
    Array.from({ length: count }, (_, index) =>
      api.book(request(index % seededVehicles.length, serviceIds.wheelAlignment, startUtc), crypto.randomUUID()),
    ),
  );
  const { created, conflict, serverError, other } = summarizeRace(results.map((result) => result.status));
  say(created === 1 && conflict === count - 1, `${count} requests for ${startUtc}: ${created} × 201, ${conflict} × 409`);
  say(serverError === 0 && other === 0, `${serverError} × 5xx, ${other} × other`);
  await cancelAll(api, say, results);
}

async function idempotentRetry(api: Api, say: Say) {
  const { startUtc } = await freeSlot(api, serviceIds.evBatteryCheck);
  const key = crypto.randomUUID();
  const body = request(0, serviceIds.evBatteryCheck, startUtc);
  const first = await api.book(body, key);
  say(first.status === 201, `First send with key ${key.slice(0, 8)}…: ${first.status}`);
  const again = await api.book(body, key);
  say(again.status === 201 && again.body?.id === first.body?.id, `Same key, same body: ${again.status}, same appointment: ${again.body?.id === first.body?.id}`);
  // Another vehicle of the SAME customer: keys are scoped per customer, so another customer's request would be a new one.
  const changed = await api.book(request(2, serviceIds.evBatteryCheck, startUtc), key);
  say(changed.status === 422, `Same key, different body: ${changed.status} ${changed.problem?.code ?? ''}`);
  await cancelAll(api, say, [first, again, changed]);
}

async function cancelFreesSlot(api: Api, say: Say) {
  const { date, startUtc } = await freeSlot(api, serviceIds.wheelAlignment);
  const isOffered = async () => {
    const result = await api.availability(dealershipIds.saigon, serviceIds.wheelAlignment, date);
    return result.body?.slots.some((slot) => slot.startUtc === startUtc);
  };
  const body = request(0, serviceIds.wheelAlignment, startUtc);

  const first = await api.book(body, crypto.randomUUID());
  say(first.status === 201, `Book ${startUtc}: ${first.status}`);
  say((await isOffered()) === false, 'The slot is no longer offered');
  if (first.body) say((await api.cancel(first.body.id)).status === 204, 'Cancel: 204');
  say((await isOffered()) === true, 'The slot is offered again');
  const second = await api.book(body, crypto.randomUUID());
  say(second.status === 201, `Book it again: ${second.status}`);
  await cancelAll(api, say, [second]);
}

async function errorFormat(api: Api, say: Say) {
  const calls = [
    { label: 'Broken JSON body', status: 400, code: 'validation_failed', result: await api.send('POST', '/v1/appointments', { rawBody: '{' }) },
    { label: 'Unknown route', status: 404, code: 'not_found', result: await api.send('GET', '/v1/no-such-route') },
    {
      label: 'Date as 12-01-2027',
      status: 400,
      code: 'validation_failed',
      result: await api.send('GET', `/v1/availability?dealershipId=${dealershipIds.saigon}&serviceTypeId=${serviceIds.brakeService}&date=12-01-2027`),
    },
  ];
  for (const { label, status, code, result } of calls) {
    say(isProblemResponse(result, status, code), `${label}: ${result.status} ${result.contentType ?? 'no media type'} ${JSON.stringify(result.problem)}`);
  }
}

function Scenario({ title, about, run, children }: { title: string; about: string; run: (say: Say) => Promise<void>; children?: ReactNode }) {
  const [lines, setLines] = useState<{ passed: boolean; text: string }[]>([]);
  const [running, setRunning] = useState(false);

  async function start() {
    setRunning(true);
    setLines([]);
    const say: Say = (passed, text) => setLines((old) => [...old, { passed, text }]);
    try {
      await run(say);
    } catch (error) {
      say(false, error instanceof Error ? error.message : String(error));
    }
    setRunning(false);
  }

  return (
    <article className="card">
      <h2>{title}</h2>
      <p>{about}</p>
      {children}
      <button className="primary" disabled={running} onClick={start}>{running ? 'Running…' : 'Run'}</button>
      <ul className="results" aria-live="polite">
        {lines.map((line, index) => (
          <li key={index} className={line.passed ? 'pass' : 'fail'}>
            {line.passed ? '✓ Pass: ' : '✗ Fail: '}{line.text}
          </li>
        ))}
      </ul>
    </article>
  );
}

export function DemoLab({ api }: { api: Api }) {
  // Kept as typed text, so typing "15" is not clamped after the "1".
  const [count, setCount] = useState('20');

  return (
    <>
      <p>Each card calls the real API and checks its answer. The requests are listed in the log below.</p>
      <Scenario title="No double-booking" about="Two customers ask for the only Lift bay at the same time, then one car asks to be in two places." run={(say) => doubleBook(api, say)} />
      <Scenario
        title="Race for one slot"
        about="Many requests for one slot at once: exactly one may win. The browser keeps 6 in flight at a time over HTTP/1.1. This shows the outcome; the integration tests check each database constraint on its own."
        run={(say) => race(api, say, clampRaceCount(count))}
      >
        <label>
          Requests{' '}
          <input type="number" min={2} max={50} value={count} onChange={(event) => setCount(event.target.value)} onBlur={() => setCount(String(clampRaceCount(count)))} />
        </label>{' '}
      </Scenario>
      <Scenario title="Safe retry (Idempotency-Key)" about="A retried request must not book twice." run={(say) => idempotentRetry(api, say)} />
      <Scenario title="Cancel frees the slot" about="Book, cancel, and book the same time again." run={(say) => cancelFreesSlot(api, say)} />
      <Scenario title="One error format" about="Every error is application/problem+json with a stable code." run={(say) => errorFormat(api, say)} />
    </>
  );
}
