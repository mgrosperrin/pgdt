-- A role only sees and changes the rows that a policy accepts. The owner of the table still has all of them.
ALTER TABLE {{schema:identifier}}.{{table:identifier}} ENABLE ROW LEVEL SECURITY;

CREATE POLICY {{name:identifier}} ON {{schema:identifier}}.{{table:identifier}}
USING ({{column:identifier}} = current_user);
