-- Родительские операции и безопасные технические этапы. Доступ по владельцу.
CREATE TABLE bot_traces (
    trace_id uuid PRIMARY KEY,
    actor_id bigint NOT NULL CHECK (actor_id > 0),
    request_id uuid NOT NULL UNIQUE,
    started_at timestamptz NOT NULL,
    kind text NOT NULL,
    spans jsonb NOT NULL CHECK (jsonb_typeof(spans) = 'array')
);
CREATE INDEX bot_traces_owner_time ON bot_traces(actor_id, started_at DESC);
