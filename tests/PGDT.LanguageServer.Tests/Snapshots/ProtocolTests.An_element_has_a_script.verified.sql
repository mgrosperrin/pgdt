CREATE TABLE "public"."t" (
    "id" integer NOT NULL,
    CONSTRAINT "t_key" PRIMARY KEY ("id")
);

COMMENT ON TABLE "public"."t" IS 'x';
