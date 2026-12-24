CREATE TABLE lines (quantity int NOT NULL, price numeric(10,2) NOT NULL, total numeric(12,2) GENERATED ALWAYS AS (quantity * price) STORED, first text, last text,
  full_name text GENERATED ALWAYS AS (first || ' ' || last) STORED, name_length int GENERATED ALWAYS AS (length(lines.first)) STORED,
  is_big boolean GENERATED ALWAYS AS (quantity > 10 AND price >= 5) STORED, search tsvector GENERATED ALWAYS AS (to_tsvector('english'::regconfig, coalesce(first, ''))) STORED);
