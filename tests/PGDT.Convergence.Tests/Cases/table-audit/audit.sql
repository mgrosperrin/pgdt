CREATE SCHEMA audit;
CREATE TABLE audit.event (id bigserial, at timestamp(3) without time zone NOT NULL DEFAULT (now() AT TIME ZONE 'UTC'), who name NOT NULL DEFAULT CURRENT_USER, db name DEFAULT current_database(), pid integer DEFAULT pg_backend_pid(), from_address inet DEFAULT inet_client_addr(), old_row jsonb, new_row jsonb, changed boolean GENERATED ALWAYS AS (old_row IS DISTINCT FROM new_row) STORED);
CREATE TABLE audit.setting (name text, value text DEFAULT current_setting('application_name', true), at timestamptz DEFAULT clock_timestamp());
