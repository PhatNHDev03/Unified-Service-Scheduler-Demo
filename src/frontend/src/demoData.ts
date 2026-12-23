// The deterministic ids of the development seed data (spec 008). No endpoint lists customers, so the UI names them here.
export const dealershipIds = { saigon: '11111111-1111-1111-1111-111111111111' };

export const serviceIds = {
  brakeService: '44444444-4444-4444-4444-444444444445', // one Lift bay
  wheelAlignment: '44444444-4444-4444-4444-444444444446', // one Alignment bay
  evBatteryCheck: '44444444-4444-4444-4444-444444444447', // one EV bay
};

export const customers = [
  { id: '22222222-2222-2222-2222-222222222222', name: 'Tran Thi Mai' },
  { id: '22222222-2222-2222-2222-222222222223', name: 'Le Van Hung' },
];

export const seededVehicles = [
  { customerId: customers[0].id, vehicleId: '33333333-3333-3333-3333-333333333333' }, // Toyota Camry
  { customerId: customers[1].id, vehicleId: '33333333-3333-3333-3333-333333333335' }, // VinFast VF 8
  { customerId: customers[0].id, vehicleId: '33333333-3333-3333-3333-333333333334' }, // Honda CR-V
];
