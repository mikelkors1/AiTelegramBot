-- Настройки согласия, подтверждённый город и постоянная очередь доставки.
CREATE TABLE notification_settings (
    actor_id bigint PRIMARY KEY REFERENCES agent_users(owner_id),
    destination_chat_id bigint NOT NULL CHECK (destination_chat_id > 0),
    city jsonb,
    briefing_enabled boolean NOT NULL DEFAULT false,
    CHECK (NOT briefing_enabled OR city IS NOT NULL)
);

CREATE TABLE notification_city_choices (
    choice_id uuid PRIMARY KEY,
    actor_id bigint NOT NULL REFERENCES agent_users(owner_id),
    destination_chat_id bigint NOT NULL CHECK (destination_chat_id > 0),
    city jsonb NOT NULL,
    expires_at timestamptz NOT NULL
);
CREATE INDEX notification_city_choices_actor ON notification_city_choices(actor_id);

CREATE TABLE notification_jobs (
    event_id text PRIMARY KEY,
    actor_id bigint NOT NULL REFERENCES agent_users(owner_id),
    destination_chat_id bigint NOT NULL CHECK (destination_chat_id > 0),
    kind text NOT NULL CHECK (kind IN ('reminder_delivery', 'daily_briefing')),
    due_at timestamptz NOT NULL,
    expires_at timestamptz NOT NULL CHECK (expires_at >= due_at),
    next_at timestamptz NOT NULL,
    status text NOT NULL DEFAULT 'pending' CHECK (status IN ('pending','sending','sent','failed','missed','cancelled')),
    attempts integer NOT NULL DEFAULT 0 CHECK (attempts BETWEEN 0 AND 3),
    lease_id uuid,
    lease_until timestamptz,
    last_error text,
    body text,
    CHECK ((status = 'sending') = (lease_id IS NOT NULL AND lease_until IS NOT NULL))
);
CREATE INDEX notification_jobs_ready ON notification_jobs(next_at, due_at) WHERE status IN ('pending','sending');
