-- Миграция 003: сохранённый выбор города для inline-кнопок погоды.
-- Привязывает варианты к владельцу, чату и ревизии диалога; ограничивает срок.
-- Одноразовое получение варианта предотвращает повторную генерацию по двойному клику.
CREATE TABLE weather_selections (
    selection_id uuid PRIMARY KEY,
    owner_id bigint NOT NULL CHECK (owner_id > 0),
    chat_id bigint NOT NULL REFERENCES conversation_users(chat_id) ON DELETE CASCADE,
    revision bigint NOT NULL CHECK (revision >= 0),
    options jsonb NOT NULL CHECK (jsonb_typeof(options) = 'array'
        AND jsonb_array_length(options) BETWEEN 2 AND 100 AND octet_length(options::text) <= 65536),
    expires_at timestamptz NOT NULL CHECK (isfinite(expires_at)),
    used boolean NOT NULL DEFAULT false
);
CREATE INDEX weather_selections_by_chat ON weather_selections(chat_id, owner_id);
