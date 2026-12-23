import type { LogEntry } from '../api';
import { toCurl } from '../lib';

function pretty(json: string): string {
  try {
    return JSON.stringify(JSON.parse(json), null, 2);
  } catch {
    return json;
  }
}

export function RequestLog({ entries }: { entries: LogEntry[] }) {
  return (
    <details className="card log">
      <summary>Request log ({entries.length})</summary>
      {entries.map((entry) => (
        <details key={entry.id}>
          <summary>
            <span className={entry.status >= 200 && entry.status < 300 ? 'pass' : entry.status === 409 ? 'warn' : 'fail'}>
              {entry.status || 'no response'}
            </span>{' '}
            {entry.method} {entry.url.replace(window.location.origin, '')} · {entry.latencyMs} ms
          </summary>
          {entry.idempotencyKey && <p>Idempotency-Key: <code>{entry.idempotencyKey}</code></p>}
          {entry.location && <p>Location: <code>{entry.location}</code></p>}
          {entry.requestBody !== undefined && <pre>{pretty(entry.requestBody)}</pre>}
          {entry.responseBody && <pre>{pretty(entry.responseBody)}</pre>}
          <button onClick={() => navigator.clipboard.writeText(toCurl(entry))}>Copy as cURL</button>
        </details>
      ))}
    </details>
  );
}
