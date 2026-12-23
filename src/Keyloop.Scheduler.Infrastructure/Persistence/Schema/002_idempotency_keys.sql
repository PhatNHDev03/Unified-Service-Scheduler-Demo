-- Spec 005 / HLD §4, §6.2. One row per (customer, Idempotency-Key). The row is claimed inside the booking transaction
-- before the appointment is inserted, and its response is filled in before COMMIT, so key and appointment appear together.
CREATE TABLE idempotency_keys (
    customer_id   uuid        NOT NULL,
    key           text        NOT NULL,
    request_hash  text        NOT NULL,
    status_code   integer     NULL,
    response_body jsonb       NULL,
    created_at    timestamptz NOT NULL,
    expires_at    timestamptz NOT NULL,
    CONSTRAINT pk_idempotency_keys PRIMARY KEY (customer_id, key),
    CONSTRAINT fk_idempotency_keys_customer FOREIGN KEY (customer_id) REFERENCES customers (id),
    CONSTRAINT ck_idempotency_keys_key_length CHECK (char_length(key) BETWEEN 1 AND 128),
    CONSTRAINT ck_idempotency_keys_response CHECK ((status_code IS NULL) = (response_body IS NULL)),
    CONSTRAINT ck_idempotency_keys_expiry CHECK (expires_at > created_at)
);

CREATE INDEX ix_idempotency_keys_expires_at ON idempotency_keys (expires_at);
