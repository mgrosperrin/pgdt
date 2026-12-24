CREATE EXTENSION btree_gist;
CREATE TABLE booking (
    id int, room int, during tstzrange, area circle, canceled boolean, note text,
    CONSTRAINT booking_during EXCLUDE USING gist (during WITH &&),
    CONSTRAINT booking_room EXCLUDE USING gist (room WITH =, during WITH &&) WHERE (NOT canceled),
    CONSTRAINT booking_area EXCLUDE USING gist (area WITH &&) INCLUDE (id) WITH (fillfactor = 70) DEFERRABLE INITIALLY DEFERRED,
    CONSTRAINT booking_hash EXCLUDE USING hash (note WITH =),
    CONSTRAINT booking_btree EXCLUDE (room WITH =, note DESC NULLS LAST WITH =),
    CONSTRAINT booking_expression EXCLUDE (lower(note) COLLATE "C" text_pattern_ops WITH OPERATOR(pg_catalog.=), (id + 1) WITH =),
    CONSTRAINT booking_spgist EXCLUDE USING spgist (during range_ops WITH -|-),
    EXCLUDE USING gist (during WITH &&, room WITH <>),
    EXCLUDE (id WITH =) DEFERRABLE);
COMMENT ON CONSTRAINT booking_room ON booking IS 'one at a time';
