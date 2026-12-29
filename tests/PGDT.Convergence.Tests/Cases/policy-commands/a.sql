CREATE SCHEMA app;
CREATE TABLE app.doc (id int PRIMARY KEY, owner_name text NOT NULL, team_id int, state varchar(10), tags text[], due date);
CREATE TABLE app.member (team_id int, login text, is_admin boolean NOT NULL DEFAULT false);
ALTER TABLE app.doc ENABLE ROW LEVEL SECURITY;

CREATE POLICY everything ON app.doc;
CREATE POLICY a ON app.doc USING (owner_name = current_user);
CREATE POLICY b ON app.doc FOR SELECT TO app_reader USING (true);
CREATE POLICY c ON app.doc FOR INSERT TO app_writer, "Sales Team" WITH CHECK (owner_name = current_user);
CREATE POLICY d ON app.doc FOR UPDATE TO app_writer USING (owner_name = current_user) WITH CHECK (state <> 'done');
CREATE POLICY e ON app.doc FOR DELETE TO PUBLIC USING (state = 'draft');
CREATE POLICY "No one else" ON app.doc AS RESTRICTIVE FOR ALL USING (due > '2020-01-01') WITH CHECK (team_id IN (1, 2, 3));
CREATE POLICY f ON app.doc AS PERMISSIVE FOR SELECT USING ('x' = ANY (tags) OR tags IS NULL);
COMMENT ON POLICY a ON app.doc IS 'Only their own';
