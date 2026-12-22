-- Keyloop Scheduler: initial schema (spec 002, HLD §4 and §6).
-- Plain SQL on purpose: exclusion constraints and composite foreign keys are the heart of the design.

CREATE EXTENSION IF NOT EXISTS btree_gist;

CREATE TABLE dealerships (
    id              uuid        PRIMARY KEY,
    name            text        NOT NULL,
    address         text        NOT NULL,
    time_zone       text        NOT NULL,
    open_time       time        NOT NULL,
    close_time      time        NOT NULL,
    is_active       boolean     NOT NULL,
    created_at_utc  timestamptz NOT NULL,
    updated_at_utc  timestamptz NOT NULL,
    created_by      text        NULL,
    updated_by      text        NULL,
    CONSTRAINT ck_dealerships_hours CHECK (close_time > open_time)
);

CREATE TABLE skills (
    id    uuid PRIMARY KEY,
    name  text NOT NULL
);

CREATE TABLE service_types (
    id                  uuid PRIMARY KEY,
    name                text NOT NULL,
    duration_minutes    int  NOT NULL,
    required_skill_id   uuid NOT NULL REFERENCES skills (id),
    required_bay_type   text NOT NULL,
    CONSTRAINT ck_service_types_duration CHECK (duration_minutes > 0),
    CONSTRAINT ck_service_types_bay_type CHECK (required_bay_type IN ('General', 'Lift', 'Alignment', 'EV'))
);

CREATE TABLE technicians (
    id             uuid    PRIMARY KEY,
    dealership_id  uuid    NOT NULL REFERENCES dealerships (id),
    name           text    NOT NULL,
    is_active      boolean NOT NULL,
    -- Target of the composite foreign key from appointments: a technician must belong to the appointment's dealership.
    CONSTRAINT uq_technicians_dealership_id UNIQUE (dealership_id, id)
);

CREATE TABLE technician_skills (
    technician_id  uuid NOT NULL REFERENCES technicians (id),
    skill_id       uuid NOT NULL REFERENCES skills (id),
    PRIMARY KEY (technician_id, skill_id)
);

CREATE TABLE service_bays (
    id             uuid    PRIMARY KEY,
    dealership_id  uuid    NOT NULL REFERENCES dealerships (id),
    name           text    NOT NULL,
    bay_type       text    NOT NULL,
    is_active      boolean NOT NULL,
    CONSTRAINT ck_service_bays_bay_type CHECK (bay_type IN ('General', 'Lift', 'Alignment', 'EV')),
    CONSTRAINT uq_service_bays_dealership_id UNIQUE (dealership_id, id)
);

CREATE TABLE customers (
    id     uuid PRIMARY KEY,
    name   text NOT NULL,
    email  text NOT NULL,
    phone  text NOT NULL
);

CREATE TABLE vehicles (
    id           uuid PRIMARY KEY,
    customer_id  uuid NOT NULL REFERENCES customers (id),
    vin          text NOT NULL,
    make         text NOT NULL,
    model        text NOT NULL,
    year         int  NOT NULL,
    CONSTRAINT uq_vehicles_vin UNIQUE (vin),
    -- Target of the composite foreign key from appointments: a vehicle must belong to the appointment's customer.
    CONSTRAINT uq_vehicles_customer_id UNIQUE (customer_id, id)
);

CREATE TABLE appointments (
    id               uuid        PRIMARY KEY,
    dealership_id    uuid        NOT NULL REFERENCES dealerships (id),
    customer_id      uuid        NOT NULL REFERENCES customers (id),
    vehicle_id       uuid        NOT NULL,
    service_type_id  uuid        NOT NULL REFERENCES service_types (id),
    technician_id    uuid        NOT NULL,
    service_bay_id   uuid        NOT NULL,
    start_utc        timestamptz NOT NULL,
    end_utc          timestamptz NOT NULL,
    status           text        NOT NULL,
    created_at       timestamptz NOT NULL,
    cancelled_at     timestamptz NULL,

    CONSTRAINT fk_appointments_technician_dealership
        FOREIGN KEY (dealership_id, technician_id) REFERENCES technicians (dealership_id, id),
    CONSTRAINT fk_appointments_bay_dealership
        FOREIGN KEY (dealership_id, service_bay_id) REFERENCES service_bays (dealership_id, id),
    CONSTRAINT fk_appointments_vehicle_customer
        FOREIGN KEY (customer_id, vehicle_id) REFERENCES vehicles (customer_id, id),

    CONSTRAINT ck_appointments_interval CHECK (end_utc > start_utc),
    CONSTRAINT ck_appointments_status CHECK (status IN ('Confirmed', 'Cancelled')),
    CONSTRAINT ck_appointments_cancelled CHECK ((status = 'Cancelled') = (cancelled_at IS NOT NULL)),

    -- The guarantee: no two Confirmed appointments share a technician, bay or vehicle at overlapping times.
    -- Half-open ranges '[)': an appointment ending at 10:00 does not conflict with one starting at 10:00.
    CONSTRAINT ex_technician_no_overlap EXCLUDE USING gist (
        technician_id WITH =,
        tstzrange(start_utc, end_utc, '[)') WITH &&
    ) WHERE (status = 'Confirmed'),
    CONSTRAINT ex_bay_no_overlap EXCLUDE USING gist (
        service_bay_id WITH =,
        tstzrange(start_utc, end_utc, '[)') WITH &&
    ) WHERE (status = 'Confirmed'),
    CONSTRAINT ex_vehicle_no_overlap EXCLUDE USING gist (
        vehicle_id WITH =,
        tstzrange(start_utc, end_utc, '[)') WITH &&
    ) WHERE (status = 'Confirmed')
);

-- Serves the daily technician load counts. (The availability day query is answered by a GiST exclusion index, HLD §6.3.)
CREATE INDEX ix_appointments_dealership_start_confirmed
    ON appointments (dealership_id, start_utc)
    WHERE status = 'Confirmed';
