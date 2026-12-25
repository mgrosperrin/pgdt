CREATE TABLE planning.tasks (
    id       integer GENERATED ALWAYS AS IDENTITY,
    title    text NOT NULL,
    owner_id integer,
    CONSTRAINT tasks_pkey PRIMARY KEY (id),
    CONSTRAINT tasks_owner FOREIGN KEY (owner_id) REFERENCES shell.users (id) ON DELETE SET NULL
);
