import { useEffect, useMemo, useState } from 'react';
import { createApi, type Dealership, type LogEntry, type ServiceType } from './api';
import { loadBookings, saveBookings, type SavedBooking } from './bookings';
import { BookingFlow } from './components/BookingFlow';
import { DemoLab } from './components/DemoLab';
import { MyBookings } from './components/MyBookings';
import { RequestLog } from './components/RequestLog';
import { describeProblem } from './lib';

const tabs = { book: 'Book a service', bookings: 'My bookings', lab: 'Demo lab' } as const;
type Tab = keyof typeof tabs;

function tabFromHash(): Tab {
  const hash = window.location.hash.slice(1);
  return hash in tabs ? (hash as Tab) : 'book';
}

export function App() {
  const [log, setLog] = useState<LogEntry[]>([]);
  const api = useMemo(
    () => createApi((url, init) => fetch(url, init), (entry) => setLog((old) => [entry, ...old].slice(0, 200)), window.location.origin),
    [],
  );

  // The tab lives in the URL hash, so a reload stays on it and no router is needed.
  const [tab, setTab] = useState<Tab>(tabFromHash);
  useEffect(() => {
    const onHashChange = () => setTab(tabFromHash());
    window.addEventListener('hashchange', onHashChange);
    return () => window.removeEventListener('hashchange', onHashChange);
  }, []);

  const [dealerships, setDealerships] = useState<Dealership[]>([]);
  const [services, setServices] = useState<ServiceType[]>([]);
  const [loadError, setLoadError] = useState('');
  const [ready, setReady] = useState<boolean | null>(null);
  const [swagger, setSwagger] = useState(false); // mapped in Development only
  useEffect(() => {
    void (async () => {
      const [dealershipResult, serviceResult] = await Promise.all([api.dealerships(), api.serviceTypes()]);
      setDealerships(dealershipResult.body?.items ?? []);
      setServices(serviceResult.body?.items ?? []);
      const failed = [dealershipResult, serviceResult].find((result) => !result.ok);
      setLoadError(failed ? describeProblem(failed.status, failed.problem) : '');
    })();
    fetch('/swagger/v1/swagger.json').then((response) => setSwagger(response.ok), () => setSwagger(false));
    fetch('/health/ready').then((response) => setReady(response.ok), () => setReady(false));
  }, [api]);

  const [bookings, setBookings] = useState<SavedBooking[]>(loadBookings);
  useEffect(() => saveBookings(bookings), [bookings]);

  return (
    <>
      <header>
        <h1>Service Scheduler <small>demo</small></h1>
        <nav>
          {(Object.keys(tabs) as Tab[]).map((name) => (
            <a key={name} href={`#${name}`} aria-current={tab === name ? 'page' : undefined}>
              {tabs[name]}
            </a>
          ))}
          {swagger && <a href="/swagger">Swagger</a>}
        </nav>
        <span className={ready === false ? 'chip bad' : 'chip'}>
          {ready === null ? 'Checking the API…' : ready ? 'API ready' : 'API not ready'}
        </span>
      </header>
      <main>
        {loadError && <p className="error" role="alert">{loadError}</p>}
        {/* All three stay mounted, so switching tabs does not lose a half-made booking or a lab result. */}
        <section hidden={tab !== 'book'}>
          <BookingFlow
            api={api}
            dealerships={dealerships}
            services={services}
            onBooked={(booking) => setBookings((old) => [booking, ...old.filter((other) => other.id !== booking.id)])}
          />
        </section>
        <section hidden={tab !== 'bookings'}>
          <MyBookings api={api} bookings={bookings} onChange={setBookings} />
        </section>
        <section hidden={tab !== 'lab'}>
          <DemoLab api={api} />
        </section>
        <RequestLog entries={log} />
      </main>
    </>
  );
}
