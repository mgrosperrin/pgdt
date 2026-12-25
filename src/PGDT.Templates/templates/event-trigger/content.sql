CREATE FUNCTION {{schema:identifier}}.{{name:identifier}}()
RETURNS event_trigger
LANGUAGE plpgsql
AS $$
BEGIN
    -- TG_TAG is the command, such as CREATE TABLE.
    RAISE LOG 'The structure of the database changes: %', tg_tag;
END;
$$;

-- Only a superuser can create it. It also runs during a deployment.
CREATE EVENT TRIGGER {{name:identifier}} ON ddl_command_end
EXECUTE FUNCTION {{schema:identifier}}.{{name:identifier}}();
