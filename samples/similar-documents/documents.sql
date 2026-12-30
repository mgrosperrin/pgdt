CREATE EXTENSION vector;

CREATE SCHEMA library;

CREATE TABLE library.documents (
    id bigint GENERATED ALWAYS AS IDENTITY,
    title text NOT NULL,
    meaning vector(384) NOT NULL,
    CONSTRAINT documents_pkey PRIMARY KEY (id)
);

CREATE INDEX documents_meaning_idx ON library.documents USING hnsw (meaning vector_cosine_ops);

CREATE FUNCTION library.similar_to(document bigint, maximum integer) RETURNS TABLE (id bigint, title text)
LANGUAGE sql STABLE
AS $$
    SELECT d.id, d.title
    FROM library.documents d, library.documents wanted
    WHERE wanted.id = document AND d.id <> document
    ORDER BY d.meaning <=> wanted.meaning
    LIMIT maximum
$$;
