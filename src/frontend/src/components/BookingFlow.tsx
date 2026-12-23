import { useEffect, useState } from 'react';
import type { Api, Appointment, Availability, Dealership, Problem, ServiceType, Vehicle } from '../api';
import type { SavedBooking } from '../bookings';
import { customers } from '../demoData';
import { describeProblem, isoDatePlusDays, localDateTime, localTime } from '../lib';

const steps = ['Dealership', 'Service', 'Vehicle', 'Time', 'Confirm'];

interface Props {
  api: Api;
  dealerships: Dealership[];
  services: ServiceType[];
  onBooked: (booking: SavedBooking) => void;
}

export function BookingFlow({ api, dealerships, services, onBooked }: Props) {
  const [step, setStep] = useState(0);
  const [dealership, setDealership] = useState<Dealership>();
  const [service, setService] = useState<ServiceType>();
  const [customerId, setCustomerId] = useState('');
  const [vehicles, setVehicles] = useState<Vehicle[]>([]);
  const [vehicle, setVehicle] = useState<Vehicle>();
  const [vehicleError, setVehicleError] = useState('');
  const [vehicleAttempt, setVehicleAttempt] = useState(0);
  const [date, setDate] = useState(() => isoDatePlusDays(new Date(), 1));
  const [availability, setAvailability] = useState<Availability>();
  const [startUtc, setStartUtc] = useState('');
  // One key per reviewed booking: pressing Confirm again after a lost response replays it instead of booking twice.
  const [idempotencyKey, setIdempotencyKey] = useState('');
  const [problem, setProblem] = useState<{ status: number; body: Problem | null }>();
  const [booked, setBooked] = useState<Appointment>();
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!customerId) return;
    let stale = false;
    setVehicleError('');
    void api.vehicles(customerId).then((result) => {
      if (stale) return;
      setVehicles(result.body?.items ?? []);
      if (!result.ok) setVehicleError(describeProblem(result.status, result.problem));
    });
    return () => { stale = true; };
  }, [api, customerId, vehicleAttempt]);

  // Fetched again every time the Time step is opened, so a slot that was just taken is not offered.
  useEffect(() => {
    if (step !== 3 || !dealership || !service) return;
    let stale = false;
    setAvailability(undefined);
    setProblem(undefined);
    if (!date) return; // a cleared date must not leave the previous day's times clickable
    void api.availability(dealership.id, service.id, date).then((result) => {
      if (stale) return;
      setAvailability(result.body ?? undefined);
      if (!result.ok) setProblem({ status: result.status, body: result.problem });
    });
    return () => { stale = true; };
  }, [api, step, dealership, service, date]);

  function review(start: string) {
    setStartUtc(start);
    setIdempotencyKey(crypto.randomUUID());
    setProblem(undefined);
    setStep(4);
  }

  async function confirm() {
    if (!dealership || !service || !vehicle) return;
    setBusy(true);
    setProblem(undefined);
    const result = await api.book(
      { dealershipId: dealership.id, customerId, vehicleId: vehicle.id, serviceTypeId: service.id, startUtc },
      idempotencyKey,
    );
    setBusy(false);
    if (!result.body) {
      setProblem({ status: result.status, body: result.problem });
      return;
    }
    setBooked(result.body);
    onBooked({
      id: result.body.id,
      dealershipName: dealership.name,
      timeZone: dealership.timeZone,
      serviceName: service.name,
      vehicleLabel: `${vehicle.make} ${vehicle.model}`,
      startUtc: result.body.startUtc,
      status: result.body.status,
    });
  }

  function startAgain() {
    setBooked(undefined);
    setStartUtc('');
    setProblem(undefined);
    setStep(0);
  }

  if (booked && dealership) {
    return (
      <div className="card success" role="status">
        <h2>Booked</h2>
        <dl>
          <dt>Appointment</dt><dd><code>{booked.id}</code></dd>
          <dt>Time ({dealership.timeZone})</dt>
          <dd>{localDateTime(booked.startUtc, dealership.timeZone)} to {localTime(booked.endUtc, dealership.timeZone)}</dd>
          <dt>Technician</dt><dd><code>{booked.technicianId}</code></dd>
          <dt>Service bay</dt><dd><code>{booked.serviceBayId}</code></dd>
          <dt>Status</dt><dd>{booked.status}</dd>
        </dl>
        <button onClick={startAgain}>Book another</button> <a href="#bookings">See my bookings</a>
      </div>
    );
  }

  return (
    <>
      <ol className="steps">
        {steps.map((name, index) => (
          <li key={name}>
            <button className="link" disabled={busy || index >= step} aria-current={index === step ? 'step' : undefined} onClick={() => setStep(index)}>
              {index + 1}. {name}
            </button>
          </li>
        ))}
      </ol>

      {step === 0 && (
        <div className="grid">
          {dealerships.map((item) => (
            <button key={item.id} className="choice" onClick={() => { setDealership(item); setStep(1); }}>
              <strong>{item.name}</strong>
              <span>{item.address}</span>
              <span>{item.openTime} to {item.closeTime}, {item.timeZone}</span>
            </button>
          ))}
        </div>
      )}

      {step === 1 && (
        <div className="grid">
          {services.map((item) => (
            <button key={item.id} className="choice" onClick={() => { setService(item); setStep(2); }}>
              <strong>{item.name}</strong>
              <span>{item.durationMinutes} minutes</span>
              <span>{item.requiredBayType} bay</span>
            </button>
          ))}
        </div>
      )}

      {step === 2 && (
        <div className="card">
          <fieldset>
            <legend>Demo customer</legend>
            {customers.map((customer) => (
              <label key={customer.id}>
                <input
                  type="radio"
                  name="customer"
                  checked={customerId === customer.id}
                  onChange={() => { setCustomerId(customer.id); setVehicles([]); setVehicle(undefined); }}
                />{' '}
                {customer.name}
              </label>
            ))}
          </fieldset>
          {vehicleError && (
            <p className="error" role="alert">
              {vehicleError} <button onClick={() => setVehicleAttempt((attempt) => attempt + 1)}>Try again</button>
            </p>
          )}
          <div className="grid">
            {vehicles.map((item) => (
              <button key={item.id} className="choice" onClick={() => { setVehicle(item); setStep(3); }}>
                <strong>{item.make} {item.model}</strong>
                <span>{item.year}, VIN {item.vin}</span>
              </button>
            ))}
          </div>
        </div>
      )}

      {step === 3 && dealership && service && (
        <div className="card">
          <h2>{service.name} at {dealership.name}</h2>
          <label>Date <input type="date" value={date} onChange={(event) => setDate(event.target.value)} /></label>
          <p>Times are shown in {dealership.timeZone}. Hover a time to see it in UTC.</p>
          {problem && <p className="error" role="alert">{describeProblem(problem.status, problem.body)}</p>}
          {availability && availability.slots.length === 0 && <p>No free times on that day. Try another date.</p>}
          <div className="slots">
            {availability?.slots.map((slot) => (
              <button key={slot.startUtc} title={slot.startUtc} onClick={() => review(slot.startUtc)}>
                {localTime(slot.startUtc, dealership.timeZone)}
              </button>
            ))}
          </div>
        </div>
      )}

      {step === 4 && dealership && service && vehicle && (
        <div className="card">
          <h2>Check and confirm</h2>
          <dl>
            <dt>Dealership</dt><dd>{dealership.name}</dd>
            <dt>Service</dt><dd>{service.name}, {service.durationMinutes} minutes</dd>
            <dt>Vehicle</dt><dd>{vehicle.make} {vehicle.model}</dd>
            <dt>Time ({dealership.timeZone})</dt><dd>{localDateTime(startUtc, dealership.timeZone)}</dd>
          </dl>
          {problem && (
            <div className="error" role="alert">
              <p>{describeProblem(problem.status, problem.body)}</p>
              {problem.body?.suggestedSlots && problem.body.suggestedSlots.length > 0 && (
                <div className="slots">
                  <span>Free instead:</span>
                  {problem.body.suggestedSlots.map((slot) => (
                    <button key={slot.startUtc} title={slot.startUtc} onClick={() => review(slot.startUtc)}>
                      {localDateTime(slot.startUtc, dealership.timeZone)}
                    </button>
                  ))}
                </div>
              )}
            </div>
          )}
          <button className="primary" disabled={busy} onClick={confirm}>{busy ? 'Booking…' : 'Confirm booking'}</button>
        </div>
      )}
    </>
  );
}
