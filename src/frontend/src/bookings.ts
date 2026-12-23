// The API has no "list my appointments" endpoint, so this browser remembers what it booked.
export interface SavedBooking {
  id: string;
  dealershipName: string;
  timeZone: string;
  serviceName: string;
  vehicleLabel: string;
  startUtc: string;
  status: string;
}

const key = 'scheduler-demo.bookings';

export function loadBookings(): SavedBooking[] {
  try {
    return JSON.parse(localStorage.getItem(key) ?? '[]') as SavedBooking[];
  } catch {
    return [];
  }
}

export function saveBookings(bookings: SavedBooking[]): void {
  localStorage.setItem(key, JSON.stringify(bookings));
}
