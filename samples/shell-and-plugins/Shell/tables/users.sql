CREATE TYPE shell.user_state AS ENUM ('active', 'locked');

CREATE TABLE shell.users (
    id    integer GENERATED ALWAYS AS IDENTITY,
    name  text NOT NULL,
    state shell.user_state NOT NULL DEFAULT 'active',
    CONSTRAINT users_pkey PRIMARY KEY (id)
);

COMMENT ON TABLE shell.users IS 'The people who use the application. Plugins can refer to them.';
