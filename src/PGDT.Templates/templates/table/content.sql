CREATE TABLE {{schema:identifier}}.{{name:identifier}} (
    id bigint GENERATED ALWAYS AS IDENTITY,
    CONSTRAINT "{{name}}_pkey" PRIMARY KEY (id)
);
