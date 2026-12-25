CREATE TABLE billing.invoices (
    id       integer GENERATED ALWAYS AS IDENTITY,
    owner_id integer NOT NULL,
    total    numeric(12, 2) NOT NULL,
    CONSTRAINT invoices_pkey PRIMARY KEY (id),
    CONSTRAINT invoices_owner FOREIGN KEY (owner_id) REFERENCES shell.users (id),
    CONSTRAINT invoices_total_positive CHECK (total >= 0)
);
