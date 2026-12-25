CREATE FUNCTION {{schema:identifier}}.{{name:identifier}}()
RETURNS trigger
LANGUAGE plpgsql
AS $$
BEGIN
    -- NEW is the row as it will be, and OLD the row as it was.
    RETURN NEW;
END;
$$;

CREATE TRIGGER {{name:identifier}} BEFORE UPDATE ON {{schema:identifier}}.{{table:identifier}}
FOR EACH ROW EXECUTE FUNCTION {{schema:identifier}}.{{name:identifier}}();
