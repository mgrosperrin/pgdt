CREATE SCHEMA app;
CREATE TABLE app.doc (id int PRIMARY KEY, owner_name text NOT NULL, team_id int, state varchar(10), tags text[], due date);
CREATE TABLE app.member (team_id int, login text, is_admin boolean NOT NULL DEFAULT false);
ALTER TABLE app.doc ENABLE ROW LEVEL SECURITY;

CREATE POLICY roles ON app.doc TO app_writer, "Sales Team" USING (id > 0);
CREATE POLICY using_ ON app.doc USING (id > 1);
CREATE POLICY check_ ON app.doc USING (id > 0) WITH CHECK (id > 1);
CREATE POLICY more ON app.doc FOR UPDATE USING (id > 0) WITH CHECK (id > 5);
CREATE POLICY said ON app.doc USING (id > 0);
COMMENT ON POLICY said ON app.doc IS 'x';
CREATE POLICY new ON app.doc USING (id > 0);
