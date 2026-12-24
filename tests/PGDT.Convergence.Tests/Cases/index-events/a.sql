CREATE TABLE event (id uuid NOT NULL, at timestamp NOT NULL, kind smallint NOT NULL, payload jsonb NOT NULL, source inet, place point);
CREATE INDEX event_at ON event USING brin (at timestamp_minmax_multi_ops) WITH (autosummarize = true);
CREATE INDEX event_kind ON event (kind, at DESC) WHERE kind <> 0;
CREATE INDEX event_user ON event ((payload #>> '{user,id}'), (payload ->> 'type'));
CREATE INDEX event_source ON event USING gist (source inet_ops);
CREATE INDEX event_place ON event USING gist (place);
CREATE INDEX event_id ON event USING hash (id);
CREATE INDEX event_hour ON event (extract(hour FROM at));
CREATE INDEX event_payload ON event USING gin (payload) WHERE payload IS NOT NULL;
