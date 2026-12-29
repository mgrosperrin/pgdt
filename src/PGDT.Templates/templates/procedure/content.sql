CREATE PROCEDURE {{schema:identifier}}.{{name:identifier}}(message text)
LANGUAGE plpgsql
AS $$
BEGIN
    RAISE NOTICE '%', message;
END;
$$;
