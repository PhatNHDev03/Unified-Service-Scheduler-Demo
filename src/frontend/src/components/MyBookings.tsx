import { useState } from 'react';
import type { Api } from '../api';
import type { SavedBooking } from '../bookings';
import { describeProblem, localDateTime } from '../lib';

interface Props {
  api: Api;
  bookings: SavedBooking[];
  onChange: (update: (old: SavedBooking[]) => SavedBooking[]) => void;
}

export function MyBookings({ api, bookings, onChange }: Props) {
  const [message, setMessage] = useState('');

  async function refresh(id: string) {
    const result = await api.appointment(id);
    if (!result.body) {
      setMessage(describeProblem(result.status, result.problem));
      return;
    }
    const { status } = result.body;
    setMessage('');
    onChange((old) => old.map((booking) => (booking.id === id ? { ...booking, status } : booking)));
  }

  async function cancel(id: string) {
    const result = await api.cancel(id);
    if (!result.ok) {
      setMessage(describeProblem(result.status, result.problem));
      return;
    }
    await refresh(id);
  }

  if (bookings.length === 0) return <p>Nothing booked in this browser yet.</p>;

  return (
    <>
      {message && <p className="error" role="alert">{message}</p>}
      {bookings.map((booking) => (
        <article key={booking.id} className="card">
          <h2>{booking.serviceName}, {booking.vehicleLabel}</h2>
          <p>{booking.dealershipName}: {localDateTime(booking.startUtc, booking.timeZone)} ({booking.timeZone})</p>
          <p><strong>{booking.status}</strong> <code>{booking.id}</code></p>
          <button onClick={() => refresh(booking.id)}>Refresh</button>{' '}
          <button disabled={booking.status === 'Cancelled'} onClick={() => cancel(booking.id)}>Cancel booking</button>{' '}
          <button className="link" onClick={() => onChange((old) => old.filter((other) => other.id !== booking.id))}>Remove from list</button>
        </article>
      ))}
    </>
  );
}
