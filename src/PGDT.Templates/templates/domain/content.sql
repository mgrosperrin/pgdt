CREATE DOMAIN {{schema:identifier}}.{{name:identifier}} AS text
    CONSTRAINT format CHECK (VALUE LIKE '%_@_%');
