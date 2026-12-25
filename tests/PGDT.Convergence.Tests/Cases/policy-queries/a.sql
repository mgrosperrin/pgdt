CREATE SCHEMA app;
CREATE TABLE app.doc (id int PRIMARY KEY, owner_name text NOT NULL, team_id int, state varchar(10), tags text[], due date);
CREATE TABLE app.member (team_id int, login text, is_admin boolean NOT NULL DEFAULT false);
ALTER TABLE app.doc ENABLE ROW LEVEL SECURITY;

CREATE POLICY team ON app.doc USING (EXISTS (SELECT 1 FROM app.member m WHERE m.team_id = doc.team_id AND m.login = current_user));
CREATE POLICY team_in ON app.doc USING (team_id IN (SELECT team_id FROM app.member WHERE is_admin));
CREATE POLICY full_name ON app.doc USING (EXISTS (SELECT FROM app.member WHERE member.team_id = app.doc.team_id));
CREATE POLICY stars ON app.doc USING (id < (SELECT count(*) FROM (SELECT * FROM app.member) x));
CREATE POLICY nested ON app.doc FOR INSERT WITH CHECK (NOT EXISTS (SELECT 1 FROM app.doc other WHERE other.owner_name = doc.owner_name AND other.id <> doc.id));
CREATE POLICY row_value ON app.doc FOR SELECT USING (doc IS NOT NULL AND to_jsonb(doc.*) ? 'id');
