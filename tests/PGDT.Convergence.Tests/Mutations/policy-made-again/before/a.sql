CREATE SCHEMA app;
CREATE TABLE app.doc (id int PRIMARY KEY, owner_name text NOT NULL, team_id int, state varchar(10), tags text[], due date);
CREATE TABLE app.member (team_id int, login text, is_admin boolean NOT NULL DEFAULT false);
ALTER TABLE app.doc ENABLE ROW LEVEL SECURITY;

CREATE POLICY command ON app.doc FOR SELECT USING (id > 0);
CREATE POLICY kind ON app.doc USING (id > 0);
CREATE POLICY less ON app.doc USING (id > 0) WITH CHECK (id > 1);
COMMENT ON POLICY kind ON app.doc IS 'x';
