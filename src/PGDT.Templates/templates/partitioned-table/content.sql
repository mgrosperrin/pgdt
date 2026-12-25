CREATE TABLE {{schema:identifier}}.{{name:identifier}} (
    id bigint GENERATED ALWAYS AS IDENTITY,
    created_at date NOT NULL,
    CONSTRAINT "{{name}}_pkey" PRIMARY KEY (id, created_at)
) PARTITION BY RANGE (created_at);

CREATE TABLE {{schema:identifier}}."{{name}}_default" PARTITION OF {{schema:identifier}}.{{name:identifier}} DEFAULT;
